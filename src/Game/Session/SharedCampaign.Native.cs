using System;
using System.Collections;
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
        private string _status;
        private float _until;

        private static Assembly Loaded(string name) => AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => !a.IsDynamic && string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase));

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
                if (Battles.Running || Battles.Lobby != 0 || Battles.Busy || Battles.Recovering)
                    return "Wait for recovery or leave the existing tactical lobby in Ctrl+F9.";
                return "DCM, Keel, Steam and Seapower Multiplayer are ready. Both builds and the campaign are checked on join.";
            }
            catch (Exception) { return "Unable to read the tactical settings. Check Ctrl+F9 and the mod versions."; }
        }

        public static bool Multiplayer => _instance != null && CampaignSession.Sim != null &&
            (CampaignSession.Sim == _instance._session || CampaignSession.GuestDisplay);
        public static bool Guest => CampaignSession.Sim?.GuestView == true;

        public static void JoinScreen(CampaignDefinition campaign)
        {
            if (_instance == null || CampaignSession.Sim != null || _instance._wire != null) return;
            _instance._joining = campaign;
            _instance._open = true;
            _instance._notice = Requirements() ?? "Join  /  " + campaign.name;
        }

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
                    StartCoroutine(LeaveDisplay());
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
                CampaignSession.Display(_joining, loadingSeat, _projection, Submit, failed =>
                {
                    _loading = false;
                    if (_guest != loadingSeat) return;
                    if (failed != null) Close(failed);
                    else if (_guest?.Frame?.Phase == "Ready") _open = true;
                });
            }
            else if (CampaignSession.GuestDisplay)
                _projection.Apply(CampaignSession.Sim, view);
            else if (CampaignSession.Sim == null)
                Close("Left shared campaign.");
        }

        private IEnumerator LeaveDisplay()
        {
            _leaving = true;
            _guest?.Renames.Detach();
            _open = false;
            yield return CampaignSession.LeaveForBattle(false);
            _projection = null;
            _leaving = false;
            if (_guest == null) yield break;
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
            GUILayout.Label(!_guest.InputReady ? "Waiting for a fresh map" : $"Last map update   /   {_guest.Age} ms ago");
            GUILayout.Label("Select any friendly group or aircraft on the globe, in Formation Manager or in Air Ops.");
            GUILayout.Label("Host controls time up to ×100, saves and tactical launch. Both players can answer peace offers.");
            if (_guest.Routes.Count > 0) GUILayout.Label($"Pending unit orders   /   {_guest.Routes.Count}");
            if (_guest.Routes.Unsent > 0 && Button($"Cancel {_guest.Routes.Unsent} unsent orders"))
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
            if (feedback.Issues > 0 && Button($"Acknowledge {feedback.Issues} order notices")) feedback.Acknowledge();
            if (feedback.Issues != 0 || feedback.Outstanding != 0)
                foreach (var line in feedback.Lines) GUILayout.Label(line);
            if (frame.Phase == "Map" && CampaignSession.Active && _guest.InputReady && _guest.Chart.Problem != null)
            {
                var chart = _guest.Chart;
                GUILayout.Label(chart.Problem);
                GUILayout.BeginHorizontal();
                if (Button("Discard draft and show host chart")) chart.Resolve(false);
                if (chart.Review && Button("Replace host chart with draft")) chart.Resolve(true);
                GUILayout.EndHorizontal();
            }
            if (frame.Phase == "Map" && CampaignSession.Active && _guest.InputReady &&
                _guest.Renames.Review is GuestRenames.Draft draft)
            {
                var group = DecisionGuard.RenameGroup(CampaignSession.Sim.State, draft.Id);
                string current = group?.Name;
                GUILayout.Label("Review rename");
                GUILayout.Label("Host   /   " + (current ?? "Group unavailable"));
                GUILayout.Label("Draft   /   " + draft.Text);
                GUILayout.BeginHorizontal();
                if (Button("Keep host name")) _guest.Renames.Resolve(draft, current, false);
                if (current != null && Button("Apply draft name")) _guest.Renames.Resolve(draft, current, true);
                GUILayout.EndHorizontal();
            }
            if (frame.Phase == "Ready" && CampaignSession.Active && _guest.InputReady && Button("Ready to resume")) Submit(_guest.Request("ready"));
        }

        private void Status()
        {
            if (!Guest || !CampaignSession.Active || _guest?.Frame == null || Tactical || _open) return;
            var f = _guest.Frame;
            var text = _pairing.Suspended ? "Checking Steam lobby" :
                _guest.Pending.Feedback.Issues > 0 ? "Review orders · Ctrl+F6" :
                f.Joining ? "Host paused for map synchronization" :
                _degraded ? "Connection delayed" : !_guest.InputReady ? "Synchronizing..." :
                f.Phase == "Ready" ? "Ready to resume?   Ctrl + F6" :
                _guest.Routes.Count > 0 ? $"Unit orders pending   /   {_guest.Routes.Count}" :
                _guest.Chart.Problem != null ? "Review chart draft" :
                _guest.Renames.Review != null ? "Review pending rename" :
                f.Phase == "Battle" ? "Host loading battle..." : Time.unscaledTime < _until ? _status :
                f.Phase != "Map" ? "Campaign on hold" :
                "Shared fleet and air command";
            // Leave the actionable pause line under the clock unobstructed.
            float y = UI.Kit.WindowService.TopBarHeight + 7;
            if (f.Paused || f.Joining || !_guest.InputReady) y += (float)(52 * UI.Kit.UiScale.Factor);
            GUI.Box(new Rect(Screen.width / 2f - 235, y, 470, 25),
                "GUEST   ·   " + (f.Paused ? "Paused" : "×" + f.Speed) + "   ·   " + text + "   ·   Ctrl + F6");
        }
    }
}
