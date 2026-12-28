using System.Collections.Generic;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // The renderer may normalize coordinates. Its last acknowledged picture and
    // the authoritative chart are distinct, and drafts belong to the connection.
    internal sealed class SharedDrawings
    {
        private string _basis, _shown, _sent, _reviewBasis;
        public string Draft { get; private set; }
        public string Problem { get; private set; }
        public bool Review { get; private set; }
        public bool InFlight => _sent != null;
        public bool UseHost { get; private set; }

        public void Clear()
        {
            _sent = null;
            Displayed(null, null);
        }

        public void Displayed(string host, string shown)
        {
            _basis = host;
            _shown = shown;
            Draft = Problem = _reviewBasis = null;
            Review = UseHost = false;
        }

        public void Edit(string drawn)
        {
            if (UseHost) return;
            var draft = drawn == _shown && !InFlight ? null : drawn;
            if (draft == Draft) return;
            Draft = draft;
            if (!Review || draft == null) Problem = null;
            if (draft == null)
            {
                Review = false;
                _reviewBasis = null;
            }
        }

        public void Resolve(bool keepDraft)
        {
            if (InFlight) return;
            if (keepDraft)
            {
                if (!Review || _reviewBasis == null) return;
                _basis = _reviewBasis;
            }
            else UseHost = true;
            Problem = _reviewBasis = null;
            Review = false;
        }

        private void Complete(string error)
        {
            if (_sent == null) return;
            if (error == null)
            {
                _basis = _shown = _sent;
                if (Draft == _sent) Draft = null;
            }
            else
            {
                Review = true;
                Problem = error + " Your chart draft is still available.";
            }
            _sent = null;
        }

        // Null means the renderer was idle. An explicit clear is an empty list.
        // True means the host chart can replace the visible one.
        public bool Update(CampaignSim sim, List<MapDrawing> drawings, string host, bool changed)
        {
            if (drawings != null) Edit(GuestProjection.Pack(drawings));
            if (InFlight) return false;
            if (UseHost || Draft == null) return UseHost || changed || _basis != host;
            if (Review || _basis != host)
            {
                // Keep the exact host chart shown when review began. A later
                // change must go through review again, even before submission.
                _reviewBasis ??= host;
                Review = true;
                Problem ??= "The host's chart changed. Choose which chart to keep.";
                return false;
            }
            if (Problem != null || sim.RemoteSeat?.InputReady != true || sim.RemoteSeat.Frame.Phase != "Map" ||
                sim.State.PendingEngagement != null || sim.State.PendingMerge != null) return false;
            // A queued edit or an explicit review can resume on an idle tick.
            // Submit the retained draft even if the local layer has since changed.
            drawings ??= GuestProjection.Unpack<List<MapDrawing>>(Draft);
            var decision = new Decision { Kind = "drawings", Drawings = drawings, Key = MapLayers.Hash(_basis) };
            int length = GuestProjection.Pack(decision).Length;
            if (length > CampaignDecisions.MaxPayload || drawings.Count > CampaignDecisions.MaxDrawings)
            {
                Problem = $"Chart too large ({length}/{CampaignDecisions.MaxPayload} characters, " +
                    $"{drawings.Count}/{CampaignDecisions.MaxDrawings} entries). Remove markers or shorten labels.";
                return false;
            }
            if (!CampaignDecisions.ValidDrawings(drawings))
            {
                Problem = "Check chart anchors, polygon points and text length before sharing.";
                return false;
            }
            _sent = Draft;
            string error = sim.Decide(decision, Complete);
            if (error != null) _sent = null; // Local backpressure, no submission.
            return false;
        }
    }
}
