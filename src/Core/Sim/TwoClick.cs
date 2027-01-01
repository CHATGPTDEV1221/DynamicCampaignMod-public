using System;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework F4b: Relieve needs a confirmation) A button that acts on its second click: the first arms it ("Relieve?
    // Click again"), a second within ConfirmSeconds (real time) acts; later, it is armed again instead. Pure, for the tests.
    internal sealed class TwoClick
    {
        public const double ConfirmSeconds = 4;
        private DateTime? _armedAt;
        private int _post, _officer;
        internal string Displayed { get; private set; }

        // A commander can leave and return to the same post. An old first
        // click must never carry over to the new appointment.
        internal bool Show(string appointment)
        {
            if (Displayed == appointment) return false;
            Displayed = appointment;
            Disarm();
            return true;
        }

        // Whether it is armed now (its button says "click again").
        public bool Armed(DateTime now) => _armedAt is DateTime at && (now - at).TotalSeconds <= ConfirmSeconds;

        // A click at `now`: true when it acts (the second within ConfirmSeconds), false when it only arms.
        public bool Click(DateTime now) => Click(now, 0, 0);

        // A post may have changed hands since the first click.
        public bool Click(DateTime now, int post, int officer)
        {
            if (Armed(now) && post == _post && officer == _officer)
            {
                _armedAt = null;
                return true;
            }
            _armedAt = now;
            _post = post;
            _officer = officer;
            return false;
        }

        public void Disarm() => _armedAt = null;
    }
}
