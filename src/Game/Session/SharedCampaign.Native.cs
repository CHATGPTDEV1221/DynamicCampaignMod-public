using System;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Session
{
    internal sealed partial class SharedCampaign
    {
        private CampaignDefinition _joining;
        private CampaignSim _session;
        private GuestProjection _projection;
        private bool _loading, _leaving, _showHost;

        private static Assembly Loaded(string name) => AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => !a.IsDynamic && string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase));

        internal static string HostRequirements(CampaignDefinition campaign) =>
            CampaignInvite.Lookup(campaign?.Id) == null
                ? "This campaign needs a valid ID before it can be hosted."
                : Requirements();

        public static string Requirements()
        {
            const string missing = "Enable DCM, Keel and Seapower Multiplayer on both computers, then restart Sea Power.";
            try
            {
                var keel = Loaded("SeaPowerKeel")?.GetType("SeaPowerKeel.Keel");
                var running = keel?.GetMethod("IsRunning", new[] { typeof(string) });
                var plugin = Loaded("SeapowerMultiplayer")?.GetType("SeapowerMultiplayer.Plugin");
                if (running == null) return "Keel is missing. Enable it and restart Sea Power.";
                if (plugin == null) return "Seapower Multiplayer is missing. Enable it and restart Sea Power.";
                foreach (var id in new[] { "dynamiccampaignmod", "com.seapowermultiplayer.plugin" })
                    if (!(running.Invoke(null, new object[] { id }) is bool ok && ok))
                        return id == "dynamiccampaignmod" ? "Keel has not started DCM. Check the enabled copy." :
                            "Keel has not started Seapower Multiplayer. Check dependencies and restart.";
                var flags = BindingFlags.Public | BindingFlags.Static;
                var error = plugin.GetProperty("FatalInitError", flags)?.GetValue(null)
                            ?? plugin.GetField("FatalInitError", flags)?.GetValue(null);
                return string.IsNullOrEmpty(error as string) ? null : "Seapower Multiplayer failed to start.";
            }
            catch (Exception) { return missing; }
        }

        private string Preflight()
        {
            if (Requirements() is string missing) return missing;
            try
            {
                if (!Steamworks.SteamUser.BLoggedOn()) return "Sign in to Steam to invite or join.";
                if (!Battles.Configured(_session != null)) return "Select Steam transport in Ctrl+F9. Hosts must disable PvP.";
                if (_pending != null && Battles.Lobby == _pending.Party.Lobby)
                    return SafeEntry ? "Campaign invitation accepted. Checking the two Steam seats." : ReturnForInvite;
                if (Battles.Running || Battles.Lobby != 0 || Battles.Busy || Battles.Recovering)
                    return "Wait for recovery or leave the existing tactical lobby in Ctrl+F9.";
                return Battles.Configured(true)
                    ? "Ready to host or join. Both builds and the campaign are checked on join."
                    : "Ready to join. To host, disable PvP in Ctrl+F9.";
            }
            catch (Exception) { return "Unable to read the tactical settings. Check Ctrl+F9 and the mod versions."; }
        }

        public static bool Multiplayer => _instance != null && CampaignSession.Sim != null &&
            (CampaignSession.Sim == _instance._session || CampaignSession.GuestDisplay);
        public static bool Guest => CampaignSession.Sim?.GuestView == true;

        public static void HostScreen(CampaignSim sim)
        {
            Core.State.CampaignSlots.EnsureRun(sim.State);
            GuestProjection.UseDirectCommand(sim);
            _instance._disconnect = null;
            _instance._session = sim;
            _instance._pending = null;
            _instance._showHost = true;
        }

        private bool Unavailable(int id) => _guest == null || _guest.Frozen ||
            (_guest.Frame?.Find(id)?.Controllable != true && _guest.Frame?.Air?.Pending.ContainsKey(id) != true);

        private void UpdateDisplay()
        {
            if (_loading || _leaving || Tactical || _guest?.Frame == null || _guest.Frozen) return;
            var view = _guest.Frame;
            if (view.Phase == "Battle")
            {
                // Keep the paused globe visible until this encounter has a live host listener.
                if (_party?.CanLeaveMap(view.PhaseId) == true && CampaignSession.Active && CampaignSession.GuestDisplay)
                    BeginMapExit();
                return;
            }
            if (_projection == null)
            {
                // The host can finish a debrief before the guest's tactical loader has
                // released the scene. Wait for the bridge to park before rebuilding the globe.
                if (_party?.CanLoadMap(view.PhaseId) != true) return;
                if (CampaignSession.Sim != null || _joining == null || view.Campaign != _joining.Id)
                    throw new InvalidOperationException("Unexpected guest session.");
                _loading = true;
                _open = false;
                _projection = new GuestProjection();
                var loadingSeat = _guest;
                var owner = _party;
                string session = view.Session;
                bool StillOwned() => loadingSeat == _guest && _guest.Frame?.Session == session && owner == _party &&
                    _wire?.Connected == true && !_pairing.Suspended && !_manualBattle && !_leaving &&
                    (_openedMap ? SafeEntry : _entry?.MayOpen(owner, _clock(), SafeEntry) == true);
                CampaignSession.Display(_joining, loadingSeat, _projection, Submit, StillOwned, failed =>
                {
                    if (_guest != loadingSeat) return;
                    _loading = false;
                    if (failed != null) Close(failed);
                    else if (_guest?.Frame?.Phase == "Ready") _open = true;
                });
            }
            else if (CampaignSession.GuestDisplay)
                _projection.Apply(CampaignSession.Sim, view);
            else if (CampaignSession.Sim == null)
                Close("Left shared campaign.");
        }

        private GuestMapExit _mapExit;

        private void BeginMapExit()
        {
            if (_leaving || _mapExit != null || _pairing.Suspended || _manualBattle || CampaignSession.Loading ||
                CampaignSession.Interrupted || CampaignSession.Sim?.RemoteSeat != _guest || !CampaignSession.InCampaignScene)
                return;

            var scene = CampaignSession.CampaignScene;
            _leaving = true;
            _guest.Renames.Detach();
            _open = false;
            _mapExit = new GuestMapExit(CampaignSession.LeaveForBattle(false), () =>
                !scene.isLoaded && !CampaignSession.InCampaignScene && !CampaignSession.Active &&
                !CampaignSession.GuestDisplay && CampaignSession.Sim == null);
            TickMapExit();
        }

        private void TickMapExit()
        {
            if (_mapExit == null) return;
            var result = _mapExit.Tick();
            if (result == GuestMapExit.Result.Waiting) return;
            _mapExit = null;
            _projection = null;
            _leaving = false;
            if (result == GuestMapExit.Result.Failed)
            {
                if (CampaignSession.GuestDisplay) CampaignSession.InterruptedTransition(LoadAttempt.Purpose.Join);
                Close("The guest campaign map could not close.");
                return;
            }
            if (_guest == null) return;
            _notice = "Loading the shared mission...";
            _open = _manualBattle;
        }

        private void SeatPanel(MapFrame frame)
        {
            if (frame.Phase == "Battle")
            {
                GUILayout.Label(_manualBattle ? _notice : "Waiting for the host to load the battle. Keep this lobby open.");
                return;
            }
            GUILayout.Label("Theatre Commander   /   Guest");
            if (frame.Phase == "Hold" && CampaignSession.Sim?.Prompts?.Contact != null)
                GUILayout.Label("Hide this panel to confirm the deployment is visible.");
            GUILayout.Label(_guest.DisplayStatus ?? $"Last map update   /   {_guest.Age} ms ago");
            if (_guest.DisplayStuck && !_guest.Waiting && !_guest.Backlogged && _clock() >= _retryMapAt &&
                Button("Retry map synchronization"))
            {
                _retryMapAt = _clock() + 5000;
                RefreshMap(_wire);
            }
            GUILayout.Label("Select any friendly group or aircraft on the globe, in Formation Manager or in Air Ops.");
            GUILayout.Label("Host controls time up to ×100, saves and tactical launch. Both players can answer peace offers.");
            if (_guest.Routes.Count > 0) GUILayout.Label($"Pending unit orders   /   {_guest.Routes.Count}");
            if (_guest.Routes.Unsent > 0 && Button($"Cancel {_guest.Routes.Unsent} unsent orders", revision: _guest.Routes.Version))
            {
                _guest.Routes.CancelUnsent();
                _notice = "Unsent edits cancelled. Already sent orders may still take effect.";
            }
            if (CampaignSession.Sim?.State.WarWill.Offer != null && Button("Review peace offer"))
            {
                _open = false;
                CampaignSession.UI?.ReopenPeace();
            }
            var feedback = _guest.Pending.Feedback;
            if (feedback.Issues > 0 && Button($"Acknowledge {feedback.Issues} order notices", revision: feedback.IssueRevision)) feedback.Acknowledge();
            if (feedback.Issues != 0 || feedback.Outstanding != 0)
                foreach (var line in feedback.Lines) GUILayout.Label(line);
            if (frame.Phase == "Map" && CampaignSession.Active && _guest.InputReady && _guest.Chart.Problem != null)
            {
                var chart = _guest.Chart;
                GUILayout.Label(chart.Problem);
                if (chart.Editing) GUILayout.Label("Finish editing the chart before choosing a version.");
                else
                {
                    int revision = chart.Revision;
                    GUILayout.BeginHorizontal();
                    if (Button("Discard draft and show host chart", revision: revision)) chart.Resolve(false, revision);
                    if (chart.Review && Button("Replace host chart with draft", revision: revision)) chart.Resolve(true, revision);
                    GUILayout.EndHorizontal();
                }
            }
            if (frame.Phase == "Map" && CampaignSession.Active && _guest.InputReady &&
                _guest.Renames.Review is GuestRenames.Draft draft)
            {
                var group = DecisionGuard.RenameGroup(CampaignSession.Sim.State, draft.Id);
                string current = group?.Name;
                int version = _guest.Renames.ReviewVersion(draft, current);
                GUILayout.Label("Review rename");
                GUILayout.Label("Host   /   " + (current ?? "Group unavailable"));
                GUILayout.Label("Draft   /   " + draft.Text);
                GUILayout.BeginHorizontal();
                if (Button("Keep host name", revision: version)) _guest.Renames.Resolve(draft, current, false);
                if (current != null && Button("Apply draft name", revision: version)) _guest.Renames.Resolve(draft, current, true);
                GUILayout.EndHorizontal();
            }
            if (frame.Phase == "Ready" && CampaignSession.Active)
            {
                if (_guest.Pending.Blocked("ready")) GUILayout.Label("Waiting for the host to confirm Ready.");
                else if (!_guest.CanResume) GUILayout.Label("Ready becomes available when the map is synchronized.");
                else if (Button("Ready to resume")) Submit(_guest.ResumeRequest());
            }
        }

        private void LateUpdate()
        {
            if (!Guest || !CampaignSession.Active || _guest?.Frame == null || Tactical || _loading || _leaving) return;
            if (_open) return;
            var warning = _guest.TakeWarning(_pairing.Suspended, _degraded);
            if (warning != null) GameAlerts.Raise(warning);
        }
    }
}
