using System;
using System.Collections;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Every scheduled screen owns one ticket. Unity may run an iterator before
    // returning a handle, or deliver a queued iterator after a failed start.
    internal sealed class LoadAttempt
    {
        internal enum Purpose { Load, New, HostSaved, Join, Launch, SavedReturn }

        internal static string Guidance(Purpose purpose) => purpose switch
        {
            Purpose.Join => "The guest map did not load. Return to the main menu and request a new invitation. The host keeps your progress.",
            Purpose.HostSaved => "The campaign did not load. Return to Host Saved and select the original save.",
            Purpose.New => "The new campaign did not start. Return to campaign setup and try again.",
            Purpose.Launch => "The shared battle did not start. Restore the pre-battle checkpoint in Host Saved.",
            Purpose.SavedReturn => "The battle result was saved. Reopen the campaign from Host Saved.",
            _ => "The campaign did not load. Return to the menu and check the selected save."
        };

        private readonly Action<bool> _finished;
        private bool _entered, _installed;
        private object _owner;
        internal Sim.CampaignSim Prepared { get; private set; }

        // Preparation and installation are distinct load-screen steps. Failed
        // candidates belong only to this ticket, even if a later step throws.
        internal void Stage(Sim.CampaignSim campaign)
        {
            if (!Current || !Started || Refused || _installed || campaign == null)
                throw new InvalidOperationException("This campaign load has expired.");
            Prepared = campaign;
        }
        internal bool Refused { get; private set; }
        internal bool Installed => _installed && !Refused;

        internal void Expect(object owner)
        {
            if (Current && !Refused) _owner = owner;
        }

        internal void Refuse()
        {
            if (!Current || _installed) return;
            Refused = true;
            Prepared = null;
            _owner = null;
        }

        internal void Presented(object owner, bool scene, bool driver, bool controls)
        {
            if (Current && Started && !Refused)
                _installed = owner != null && ReferenceEquals(_owner, owner) && scene && driver && controls;
        }
        internal bool Current { get; private set; } = true;
        internal bool Started { get; private set; }
        internal bool Completed { get; private set; }

        internal LoadAttempt(Action<bool> finished) => _finished = finished;

        internal bool Begin()
        {
            if (!Current || Started) return false;
            Started = true;
            return true;
        }

        internal void Finish(bool complete)
        {
            if (!Current) return;
            Current = false;
            Prepared = null;
            _owner = null;
            // A child iterator can handle its own exception. Exhausting
            // the outer iterator is never proof of a working campaign.
            Completed = Started && complete && Installed;
            _finished?.Invoke(Completed);
        }

        internal void Scheduled(bool hasHandle)
        {
            if (Current && !_entered && !hasHandle) Finish(false);
        }

        internal IEnumerator Watch(IEnumerator operation)
        {
            if (!Current || _entered) yield break;
            _entered = true;
            bool complete = false;
            try
            {
                while (Current && operation.MoveNext()) yield return operation.Current;
                complete = true;
            }
            finally { Finish(complete); }
        }
    }
}
