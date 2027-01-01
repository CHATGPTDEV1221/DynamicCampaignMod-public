using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Battle;
using DynamicCampaignMod.Game.Session;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Map;
using DynamicCampaignMod.UI.TopBar;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using Window = SeapowerUI.Window;

namespace DynamicCampaignMod.UI
{
    // (Rework E2) The fast-forward on the campaign screen: the top bar's FAST-FORWARD opens its menu under the button
    // (ToggleFastForwardMenu); a run begun from it (StartFastForward: not while something on the screen waits for the player, nor where the
    // banner can't be laid) lays its banner over the whole screen, everything under it blurred (the map is blurred behind a banner
    // and the player has no control except STOP: the banner's dim background takes every click; the map's own clicks, the orders menus,
    // the drawing tools and the game's keys are off too: the patches' and OrdersMenu's FastForwarding.Active guards, FastForwarding.LockKeys;
    // the driver takes Space and Esc as STOP, and PauseMenuPatch swallows that Esc). As it stops the banner and the blur go
    // (FastForwardEnded) and (rework E3) the "While you were away" report docks at the side, full height (on the right, or on the left
    // when a contact waits, its screen's panel taking the right), the map centred on what stopped it in the part left free; what stopped
    // it then comes up as it would have (the contact's screen; the briefing, the victory, peace and outcome papers once the report is
    // closed; CampaignUI.Tick held them back meanwhile).
    internal sealed partial class CampaignUI
    {
        private const string FastForwardWindow = "fastForward";
        // The blur's radius (the screen's units): the map's shapes still read, its names don't.
        private const float FastBlurRadius = 6;

        private FastForwardBannerViewModel _fastBanner;
        private FrameworkElement _fastBannerView;
        private readonly List<(UIElement Element, Noesis.Effect Was)> _fastBlurred = new List<(UIElement, Noesis.Effect)>();

        private void ToggleFastForwardMenu()
        {
            if (SharedCampaign.BlockFastForward) return;
            if (WindowService.IsOpen(FastForwardWindow))
            {
                WindowService.Close(FastForwardWindow);
                return;
            }
            // ((Rework Q3.2) The screen stays locked until CONTINUE.)
            if (Report.ReportGate.Refuses(true, ReportOrEndOpen))
                return;
            // ((Tutorial lessons, the lock in the UI: fast-forward stays locked through all lessons) Opened by none of them
            // ("clock.fastforward"): their line. Free play opens it with everything else.)
            if (LessonRefuses(Tutorial.LessonGates.FastForward))
                return;
            var (x, y) = UnderFastForwardButton();
            WindowService.Show(FastForwardWindow, "Fast-forward", "FastForwardMenu.xaml", new FastForwardMenuViewModel(_sim, StartFastForward),
                // (Sized to its content, NaN as the weather panel: a layout's Width/Height default to 0, a window of no size, which
                // opened unseen: fast-forward seemed to open nothing.)
                new WindowLayout { X = x, Y = y, Width = float.NaN, Height = float.NaN });
            // ((Anchored to the button) Under it every time, not where it was last dragged to.)
            if (WindowService.WindowOf(FastForwardWindow) is Window window)
            {
                window.X = x;
                window.Y = y;
            }
        }

        // Just under the top bar's FAST-FORWARD button, in the window host's units: its screen pixels times the host's width over the
        // screen's (WindowService.HostSize, the host's own measured size where known); a fixed place if it can't be read.
        private (float X, float Y) UnderFastForwardButton()
        {
            try
            {
                if (_topBarView?.FindName("FastForwardButton") is FrameworkElement button && button.ActualWidth > 0 && UnityEngine.Screen.width > 0)
                {
                    Point at = button.PointToScreen(new Point(0, button.ActualHeight + 4));
                    var (hostWidth, _) = WindowService.HostSize();
                    float units = hostWidth / UnityEngine.Screen.width;
                    if (units > 0)
                        return (at.X * units, at.Y * units);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Fast-forward menu: the button's place not read ({e.Message}).");
            }
            return (560, 36);
        }

        // Begun, or why not (the menu says it).
        private string StartFastForward(FastForwardTarget target, DateTime? until, int operationId)
        {
            string busy = FastForwardBlocker();
            if (busy != null)
                return busy;
            string refused = FastForwarding.Start(target, until, operationId);
            if (refused != null)
                return refused;
            WindowService.Close(FastForwardWindow);
            // (The banner up, or the run called off at once: it never runs with the map under the player's hands.)
            try
            {
                ShowFastForward();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Fast-forward banner: {e}");
                FastForwarding.Abandon("its banner could not be laid over the map");
                HideFastForward();
                return "The fast-forward could not be shown, so it was stopped (the log has more).";
            }
            return null;
        }

        // What on the screen waits for the player (the simulation's own: Core/Sim/FastForward.CannotStart), or keeps the banner off.
        private string FastForwardBlocker()
        {
            if (!(CampaignView.Instance?.Content is Grid))
                return "The campaign screen isn't laid out as expected: the fast-forward can't be shown.";
            if (BattleSession.Active || _launching)
                return "A battle is starting.";
            if (_scene != null)
                return "A contact's screen is open: settle the contact first.";
            if (_viewer != null)
                return "A battle is being watched: close it first.";
            if (_split != null || _mergeShown != null)
                return "Finish sorting your groups first.";
            // ((Rework E3) A paper held back behind the "While you were away" report: said so.)
            if (OutcomeHolds)
                return WindowService.IsOpen(AwayWindow) ? "Close the While you were away report first, then read the paper." : "An Admiralty paper waits: read it first.";
            return null;
        }

        private void ShowFastForward()
        {
            // (No tool, area pick or menu left half-used under the banner; no group followed; no text box keeping the
            // keyboard.)
            _strategy.Drawing.EndTool();
            MissionPick.Cancel();
            OrdersMenu.Close();
            _follow.Stop();
            CampaignView.Instance?.Keyboard?.ClearFocus();
            if (!(CampaignView.Instance?.Content is Grid root) || FastForwarding.Run == null)
                throw new InvalidOperationException("no campaign screen grid to lay the banner on");
            // (Each of the screen's parts blurred: the banner is one of the same grid's children, so the grid itself can't be.)
            foreach (UIElement child in root.Children)
            {
                if (child.Visibility != Visibility.Visible)
                    continue;
                _fastBlurred.Add((child, child.Effect));
                child.Effect = new BlurEffect { Radius = FastBlurRadius };
            }
            _fastBanner = new FastForwardBannerViewModel(_sim, FastForwarding.Run.Record, FastForwarding.Stop);
            _fastBannerView = XamlLoader.Load("FastForwardBanner.xaml");
            _fastBannerView.DataContext = _fastBanner;
            // ((Rework M1f-3) At the mod's interface scale.)
            UiScale.Apply("ffbanner", _fastBannerView);
            Grid.SetRowSpan(_fastBannerView, Math.Max(1, root.RowDefinitions.Count));
            Grid.SetColumnSpan(_fastBannerView, Math.Max(1, root.ColumnDefinitions.Count));
            // (Over everything of the screen's, the windows and time controls too.)
            root.Children.Add(_fastBannerView);
        }

        private void HideFastForward()
        {
            if (_fastBannerView != null)
                (_fastBannerView.Parent as Panel)?.Children.Remove(_fastBannerView);
            _fastBannerView = null;
            _fastBanner = null;
            foreach (var (element, was) in _fastBlurred)
                element.Effect = was;
            _fastBlurred.Clear();
        }

        // ((Rework E3) The "While you were away" report in place of the plain alert (UI/Report/AwayReport: Core/Sim/AwayReport), docked full
        // height as a briefing is, mirrored: on the right, so that the stop's place stays in sight left of it; on the
        // left when a contact waits (its screen's mission panel takes the right: AwayLeftCover keeps the contact centred between them). The
        // alert again if it can't be shown.)
        private const string AwayWindow = "awayReport";
        // ((Rework Q3.1, c6) On the naval message's paper, 780 wide.)
        private const float AwayWidth = 780, AwayGap = 12;
        private bool _awayLeft;
        private double _awayStopLat, _awayStopLon;
        private bool _awayHasStop;

        // (The report's width: the one the player gave it, else as laid out, else its own.)
        private static double WidthOf(Window window) =>
            !double.IsNaN(window.Width) && window.Width > 0 ? window.Width : window.ActualWidth > 0 ? window.ActualWidth : AwayWidth;

        // (Which side it covers, by where its middle is (the player may have dragged it): the left half, from the map's
        // left edge to its right edge; the right half, from its left edge to the host's right.)
        private bool AwayOnLeft(Window away) => away.X + WidthOf(away) / 2 < WindowService.HostSize().Width / 2;

        // How much of the map the report covers from the left (map pixels as LeftCover's), when it is on the left.
        private double AwayLeftCover =>
            WindowService.WindowOf(AwayWindow) is Window away && AwayOnLeft(away) ? away.X + WidthOf(away) : 0;

        // How much it covers on the right, when it is there.
        private double AwayRightCover =>
            WindowService.WindowOf(AwayWindow) is Window away && !AwayOnLeft(away) ? Math.Max(0, WindowService.HostSize().Width - away.X) : 0;

        // (The contact's screen closed (played, settled, avoided) with the report docked on the left for it: back on the
        // right, the map centred on the stop again.)
        private void RedockAway()
        {
            if (!_awayLeft || !(WindowService.WindowOf(AwayWindow) is Window away))
                return;
            _awayLeft = false;
            away.X = Math.Max(0, WindowService.HostSize().Width - (float)WidthOf(away) - AwayGap);
            if (_awayHasStop)
                Center(_awayStopLat, _awayStopLon, Math.Max(0, WindowService.HostSize().Width - away.X));
        }

        // (Play pressed with the war decided behind the report (its panel waits for the report's CLOSE): said why.)
        internal bool SayWarDecidedBehindAway()
        {
            if (!WindowService.IsOpen(AwayWindow))
                return false;
            GameAlerts.Raise("The war is decided: close the While you were away report to see the result.");
            return true;
        }

        private void CentreOnStop(GeoPoint where)
        {
            // (The contact's screen centres itself, left of its panel and right of the report: OpenScene, LeftCover.)
            if (_scene != null)
                Center(where.Lat, where.Lon, ScenePanelCover);
            else
                Center(where.Lat, where.Lon, AwayRightCover);
        }

        private void FastForwardEnded(FastForwardRecord record)
        {
            HideFastForward();
            _awayHasStop = record.StopWhere.HasValue;
            if (_awayHasStop)
            {
                _awayStopLat = record.StopWhere.Value.Lat;
                _awayStopLon = record.StopWhere.Value.Lon;
            }
            try
            {
                AwayReport report = AwayReport.Of(_sim, record);
                _awayLeft = _sim.State.PendingEngagement != null;
                var (hostWidth, hostHeight) = WindowService.HostSize();
                // ((Q3.1) Docked left beside a waiting contact: no wider than the room left of the contact screen's panel (660 at 150 %
                // UI scale, the full 780 at 100 %), never under the window's least width.)
                float width = _awayLeft ? Math.Max(480, Math.Min(AwayWidth, hostWidth - BriefingX - (float)ScenePanelCover - AwayGap)) : AwayWidth;
                float top = _awayLeft ? Math.Max(BriefingY, StepsBottom + 4) : BriefingY;
                var layout = new WindowLayout
                {
                    // ((Rework Q3.4) Beside a contact, under its step strip.)
                    X = _awayLeft ? BriefingX : Math.Max(0, hostWidth - width - AwayGap), Y = top, Width = width,
                    Height = Math.Max(BriefingMinHeight, hostHeight - top - BriefingBottomGap),
                    MinWidth = 480, MinHeight = BriefingMinHeight, CanResize = true, NoScroll = true,
                };
                WindowService.Show(AwayWindow, "While you were away", "AwayReport.xaml",
                    new Report.AwayReportViewModel(_sim.State, Report.PaperPictures.Game, Strategy.FleetPictures.Game, report, OpenReport, () => _scene != null, () =>
                    {
                        if (record.StopWhere is GeoPoint at)
                            CentreOnStop(at);
                    }, () => WindowService.Close(AwayWindow)), layout);
                // (Docked where it should be each time, not where it was last dragged to.)
                if (WindowService.WindowOf(AwayWindow) is Window window)
                {
                    window.X = layout.X;
                    window.Y = layout.Y;
                }
                else
                    Plugin.Log.LogWarning("While you were away report: its window did not open.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"While you were away report: {e}");
                GameAlerts.Raise($"Fast-forward stopped: {record.StopText}");
            }
            if (record.StopWhere is GeoPoint where)
                CentreOnStop(where);
        }
    }
}
