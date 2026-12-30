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
        public string Contact, Odds, Viewer, Deployment;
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

        internal static string OfferKey(string kind, int id) => kind + "/" + id;

        public static string Answer(CampaignSim sim, AdmiraltyOrder order, AdmiraltyOperation op, bool accept,
            System.Action<string> completed = null)
        {
            if (sim.GuestView)
                return sim.Decide(new Decision { Kind = op == null ? "order" : "operation", Id = op?.Id ?? order.Id, On = accept }, completed);
            if (op != null) return accept ? sim.Admiralty.Accept(op) : sim.Admiralty.Decline(op);
            return accept ? sim.Admiralty.Accept(order) : sim.Admiralty.Decline(order);
        }
    }
}
