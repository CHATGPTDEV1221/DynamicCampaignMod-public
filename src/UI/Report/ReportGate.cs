using System.Collections.Generic;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.UI.Report
{
    // ((Rework Q3.2) One full window at a time, the battle report among them. A report arriving by itself waits behind a full window
    // (a strip window, the base, INTEL, Options, the Service Record, the Guide, the Away paper) and comes up once it closes; while it is open,
    // the rest of the screen stays locked until its CONTINUE or X: a click that would open anything is ignored (the strip, the top bar's cards
    // and bell, a base on the map, FAST-FORWARD's menu, DETAILS, Forces, AIR OPS: CampaignUI and StrategyViewModel ask here). The map still pans. The player's own Report (Victory, Messages, the Away paper) puts the full windows away
    // instead (CampaignUI.PutFullWindowsAway). Asked each tick: no list, no allocation.
    internal static class ReportGate
    {
        // Count attempts only after all intentional window blockers have
        // cleared. A broken view must never leave the campaign clock trapped.
        // Read-only copies cannot answer an order or release a host pause.
        // A missing template here must not be treated as a failed map render.
        internal sealed class Notice
        {
            internal enum Kind { Opening, Outcome, Award, Order, Operation }
            internal Kind Type { get; private set; }
            internal int Id { get; private set; }
            private int _failed;
            internal bool Waiting => _failed >= 3;

            internal void Reset() => _failed = 0;

            internal bool Open(Kind kind, int id, System.Func<bool> show)
            {
                if (Type != kind || Id != id) Reset();
                if (Waiting) return false;
                Type = kind;
                Id = id;
                try
                {
                    if (show()) { Reset(); return true; }
                }
                catch (System.Exception error) when (error is not System.OutOfMemoryException)
                {
                    // A retry is local. Never disclose a remote payload or
                    // discard a decision because its paper failed to render.
                }
                _failed++;
                return false;
            }
        }

        internal sealed class Presentation
        {
            private int _failures;
            internal string Summary { get; private set; }
            internal int? Report { get; private set; }
            internal bool Waiting => Summary != null;

            internal bool Begin(int? report)
            {
                if (Report != report) Reset();
                Report = report;
                return !Waiting;
            }

            internal bool Present(int? id, System.Func<bool> open, string fallback)
            {
                if (!Begin(id)) return false;
                bool shown = false;
                try { return shown = open(); }
                finally
                {
                    if (shown) Reset();
                    else Failed(fallback);
                }
            }

            internal void Failed(string summary)
            {
                if (++_failures >= 3) Summary = summary;
            }

            internal void Reset()
            {
                Summary = null;
                Report = null;
                _failures = 0;
            }
        }

        // The oldest unseen report of the player's side, or null: none while anything holds it. A contact's screen and a watched battle hold it
        // too. A contact opens whatever waits (CampaignUI.OpenScene closes the base, the strip window and the papers, not INTEL, Options or the
        // Service Record): the report comes up after its screen, once any of those left open is closed too, the player's to close; nothing
        // waits on anything else.
        internal static BattleReport Next(CampaignState state, bool held)
        {
            if (held)
                return null;
            BattleReport oldest = null;
            List<BattleReport> reports = state.Reports;
            for (int i = 0; i < reports.Count; i++)
            {
                BattleReport report = reports[i];
                if (!report.Seen && report.PlayerSideId == state.PlayerSideId && (oldest == null || report.At < oldest.At))
                    oldest = report;
            }
            return oldest;
        }

        // ((Rework Q4.4) Whether the end of the war waits for a report: any of the player's not yet shown, the one of the battle that ended it
        // among them, held behind a full window or not. No lock: what holds a report is the player's to close, and it comes up then (ShowReport
        // runs before ShowVictory each tick), read as it comes up; the page follows.
        internal static bool EndWaits(CampaignState state) => Next(state, false) != null;

        // Whether a click is ignored: it opens a window, and a report is open. (Closing one is always let through.)
        internal static bool Refuses(bool opening, bool reportOpen) => opening && reportOpen;

        // ((Rework Q3.4) Whether a report that comes up is the last step of a battle flow, with the step strip over it: the contact the player
        // last had on its screen (settled, left to its commander), or a battle he played (back from the battle: the screen is gone). Not a
        // strike's, nor one of the battles his commanders fought while the clock ran.
        internal static bool OfTheFlow(BattleReport report, int flowEngagement) =>
            report.EngagementId == flowEngagement && flowEngagement != 0 || !report.AutoResolved && report.StrikeOn == null && !report.OtherCommanders;
    }
}
