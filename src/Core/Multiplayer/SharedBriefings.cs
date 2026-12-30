using System.Collections.Generic;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // The host replicates the board, not the two players' window state. A seat
    // can miss the offered frame entirely, or be reading something else when
    // the other player answers. Resolve the next notice from the current board.
    internal sealed class SharedBriefings
    {
        private readonly HashSet<(bool Operation, int Id)> _shown = new();
        private readonly HashSet<(bool Operation, int Id)> _offered = new();

        internal void Clear()
        {
            _offered.Clear();
            _shown.Clear();
        }

        internal void Observe(bool operation, int id, OrderStatus status)
        {
            if (status == OrderStatus.Offered) _offered.Add((operation, id));
        }

        internal void Presented(AdmiraltyOrder order, AdmiraltyOperation operation)
        {
            if (operation != null) _shown.Add((true, operation.Id));
            else if (order != null && order.OperationId == 0) _shown.Add((false, order.Id));
        }

        private bool Pending(bool operation, int id, OrderStatus status, int automatic)
        {
            if (_shown.Contains((operation, id))) return false;
            // A completed or failed assignment has its own outcome paper.
            // Do not replay the entire history of declined offers on joining.
            return status == OrderStatus.Active ||
                status == OrderStatus.Declined && (id == automatic || _offered.Contains((operation, id)));
        }

        internal bool Next(CampaignState state, MapPrompts prompts, out AdmiraltyOrder order, out AdmiraltyOperation operation)
        {
            order = null;
            operation = null;
            foreach (var item in state.Operations)
            {
                if (!state.IsPlayerSide(item.SideId) || !Pending(true, item.Id, item.Status, prompts?.Operation ?? 0))
                    continue;
                operation = item;
                return true;
            }
            foreach (var item in state.AdmiraltyOrders)
            {
                if (item.OperationId != 0 || !state.IsPlayerSide(item.SideId) ||
                    !Pending(false, item.Id, item.Status, prompts?.Order ?? 0)) continue;
                order = item;
                return true;
            }
            return false;
        }
    }

    // Only the category crosses the wire. Never forward free-form host UI text.
    internal enum CampaignPause
    {
        None, Manual, Connecting, Sync, Lobby, Return, Deployment, Merge, Split, Outcome,
        Peace, Award, Victory, Recovery, Hold
    }

    internal static class SharedClock
    {
        internal enum ResultAction { Wait, CloseBoard, ClosePanels }

        // Other decisions and unsent plans must never be cancelled by a notice.
        internal static ResultAction ResultAccess(bool requested, bool board, bool planning, bool decisionOpen)
        {
            if (decisionOpen || board && planning) return ResultAction.Wait;
            if (requested) return ResultAction.ClosePanels;
            return board ? ResultAction.CloseBoard : ResultAction.Wait;
        }

        internal static CampaignPause Host(CampaignPause network, bool result, bool paused)
        {
            if (result) return CampaignPause.Outcome;
            if (network != CampaignPause.None) return network;
            return paused ? CampaignPause.Manual : CampaignPause.None;
        }

        internal static CampaignPause Guest(MapClient seat, MapPrompts prompts)
        {
            if (seat == null || seat.Frame == null) return CampaignPause.Connecting;
            if (!seat.InputReady || seat.Frame.Joining) return CampaignPause.Sync;
            if (seat.Frame.Phase == "Ready") return CampaignPause.Return;
            if (prompts != null && prompts.Pause != CampaignPause.None) return prompts.Pause;
            return seat.Frame.Paused ? CampaignPause.Manual : CampaignPause.None;
        }

        internal static string Badge(CampaignPause reason, bool compact) => reason switch
        {
            CampaignPause.Outcome => compact ? "RESULT" : "Open result",
            CampaignPause.Sync => compact ? "SYNC" : "Map sync",
            CampaignPause.Connecting => compact ? "JOIN" : "Connecting",
            CampaignPause.Lobby => compact ? "LOBBY" : "Verify Steam lobby",
            CampaignPause.Return => compact ? "READY" : "Guest readiness",
            CampaignPause.Recovery => compact ? "SAVE" : "Battle recovery",
            CampaignPause.Deployment => compact ? "BATTLE" : "Battle decision",
            CampaignPause.Merge => compact ? "MERGE" : "Merge pending",
            CampaignPause.Split => compact ? "SPLIT" : "Split pending",
            CampaignPause.Peace => compact ? "TERMS" : "Peace terms",
            CampaignPause.Award => compact ? "AWARD" : "Award citation",
            CampaignPause.Victory => compact ? "END" : "Campaign outcome",
            CampaignPause.Manual => compact ? "HOST" : "Host pause",
            _ => compact ? "HOLD" : "Campaign hold"
        };

        internal static string Text(CampaignPause reason, bool guest) => reason switch
        {
            CampaignPause.None => null,
            CampaignPause.Manual => guest ? "Paused by the host" : "Press Play to resume",
            CampaignPause.Connecting => "Waiting for the second player to connect",
            CampaignPause.Sync => guest ? "Synchronizing your map with the host" : "Waiting for the guest to display the map",
            CampaignPause.Lobby => "Verifying Steam lobby membership",
            CampaignPause.Return => guest ? "Confirm Ready in Ctrl+F6" : "Waiting for guest readiness",
            CampaignPause.Deployment => "Battle decision pending",
            CampaignPause.Merge => "Finish sorting the two groups",
            CampaignPause.Split => guest ? "Host is splitting a group" : "Finish splitting the group",
            CampaignPause.Outcome => guest ? "Host must read the Admiralty result" : "Unread Admiralty result",
            CampaignPause.Peace => "Peace offer awaiting an answer",
            CampaignPause.Award => guest ? "Host is reviewing a citation" : "Read the award citation",
            CampaignPause.Victory => "Campaign outcome awaiting review",
            CampaignPause.Recovery => "Battle recovery or save pending",
            _ => "Campaign on hold"
        };
    }
}
