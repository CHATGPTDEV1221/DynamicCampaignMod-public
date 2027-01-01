using System.Collections.Generic;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Only prompts that arise from the campaign travel here. Tab selection, camera
    // position, scroll and ordinary windows remain local to each player.
    internal sealed class MapPrompts
    {
        public string Contact, ContactHint, Odds, Viewer, Deployment;
        public CampaignPause Pause;

        // This names a displayed deployment, not a continuously advancing map tick.
        internal string ReadyKey(MapFrame view, long sync)
        {
            if (view?.Phase != "Hold" || Encounter <= 0 || Contact == null || Odds != null || string.IsNullOrEmpty(Deployment)) return null;
            return MapLayers.Hash(System.FormattableString.Invariant(
                $"{view.Session}:{view.PhaseId}:{view.ResumeRevision}:{view.DeploymentRevision}:{sync}:{Encounter}:{Deployment}"));
        }
        public int Encounter, Order, Operation, Report, MergeFrom, MergeInto;
        public string MergeKey;
        internal bool ShowsMerge(PendingMerge merge) =>
            merge != null && MergeFrom == merge.FromId && MergeInto == merge.IntoId;

        public int Offers;
        public int[] FinalReports;
        public Briefing Opening;
        public OrderOutcome Outcome;
        public Award Award;
    }

    // A request describes a choice. Only the host looks up live objects and executes it.
    internal sealed class Decision
    {
        public string Kind, Key, Text, Place, Type, Callsign, Expected;
        public int Id, Target, Index, Count;
        public double Lat, Lon;
        public bool On;
        public int[] Items;
        public ShipFit Fit;
        public Dictionary<string, int> Wing;
        public double[] Hours;
        public Geo.GeoPoint[] Areas;
        public int[] EditedAreas;
        public int? Price;
        public List<MapDrawing> Drawings;

        public bool ValidPoint => Lat >= -90 && Lat <= 90 && Lon >= -540 && Lon <= 540;

        internal static string DeploymentKey(int encounter, int group, int field = -1) =>
            field >= 0 ? $"sortie/{encounter}/{field}" : $"deployment/{encounter}/{group}";

        internal static string OfferKey(string kind, int id) => kind + "/" + id;
        internal string ResourceKey() => Kind + "/" + Place + "/" + Id + "/" + Type;

        internal const string RouteChanged = "The convoy route changed. Review it under Change or decline this offer.";
        internal const string RouteClosed = "This escort route is no longer available. Decline the offer or wait for it to lapse.";
        internal const string NoCargo = "The convoy could not sail. Check the route, cargo and available merchants.";
        internal const string Cancelled = "This operation could not start. Review the Admiralty board.";

        internal static string PaperNotice(string error) => error switch
        {
            RouteChanged or RouteClosed or NoCargo or Cancelled => error,
            PendingCommands.Unconfirmed => "Answer unconfirmed. Check the Admiralty board before trying again.",
            _ => "This answer could not be applied. Check the Admiralty board."
        };

        public static string Answer(CampaignSim sim, AdmiraltyOrder order, AdmiraltyOperation op, bool accept,
            System.Action<string> completed = null)
        {
            if (sim.GuestView)
                return sim.Decide(new Decision { Kind = op == null ? "order" : "operation", Id = op?.Id ?? order.Id, On = accept }, completed);
            if (op != null && accept && SharedRecovery.OwnsCampaign(sim))
            {
                if (DecisionGuard.ChangedSource(sim.State, op))
                    return sim.Admiralty.ChangeRefused(op) == null ? RouteChanged : RouteClosed;
                var error = sim.Admiralty.Accept(op);
                if (error != null || op.Status != OrderStatus.Cancelled) return error;
                return op.Template == OperationTemplate.ConvoyRun ? NoCargo : Cancelled;
            }
            if (op != null) return accept ? sim.Admiralty.Accept(op) : sim.Admiralty.Decline(op);
            return accept ? sim.Admiralty.Accept(order) : sim.Admiralty.Decline(order);
        }
    }
}
