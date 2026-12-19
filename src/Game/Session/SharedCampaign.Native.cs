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
        // Exercise the real Join and campaign scene paths on a single PC. This host is
        // in memory, paused, and has no campaign scene or save slot of its own.
        private MapConnection _exercise;
        private CampaignLink _training;
        private CampaignSim _practiceWorld;
        private int _minutes;

        private void StartExercise()
        {
            if (_wire != null || _exercise != null || CampaignSession.Sim != null || _joining == null) return;
            try
            {
                if (Requirements() is string missing) { _notice = missing; return; }
                var sim = CampaignSession.PracticeWorld(_joining);
                _minutes = 0;
                _practiceWorld = sim;
                _training = new CampaignLink(sim);
                var group = sim.State.TaskForces.Where(g => MapOrders.Eligible(sim, g))
                    .OrderByDescending(g => sim.Deck.Carriers(g).Count).FirstOrDefault();
                if (group != null)
                {
                    _training.Assign(group.Id);
                    var deck = sim.Deck.Carriers(group).FirstOrDefault();
                    if (deck != null) _training.AssignAir(deck: deck.Id);
                }
                string file = _joining.FilePath, terrain = GameFiles.HeightmapPath();
                _exercise = MapConnection.Host("127.0.0.1", 0, Version, () => MapCompatibility.Fingerprint(file, terrain));
                _notice = "Opening local guest exercise...";
                _nextFrame = 0;
            }
            catch (Exception e) { Close("Local practice unavailable: " + e.GetType().Name); }
        }

        private void RunExercise()
        {
            if (_exercise.Error != null) throw new InvalidOperationException("Practice host disconnected.");
            if (!_exercise.Connected) return;
            if (_minutes > 0 && CampaignSession.Active)
            {
                if (_practiceWorld.ClockStopped || _practiceWorld.State.Decided) _minutes = 0;
                else
                {
                    _practiceWorld.Run(60);
                    _minutes--;
                    _nextFrame = 0;
                }
            }
            var phase = _practiceWorld.ClockStopped || _practiceWorld.State.Decided ? "Hold" : "Map";
            while (_exercise.TryRead(out var message))
            {
                if (message.Resync) _publisher.Reset(message.SyncId);
                if (message.Request != null)
                    _exercise.Send(new MapMessage { Reply = _training.Handle(message.Request, phase, () => _minutes = 0) });
                _nextFrame = 0;
            }
            if (Time.unscaledTime < _nextFrame) return;
            _exercise.Send(_publisher.Publish(_training.Capture(phase, _minutes == 0, _minutes == 0 ? 0 : 60)));
            _nextFrame = Time.unscaledTime + 1;
        }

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
                if (running == null || plugin == null) return missing;
                foreach (var id in new[] { "dynamiccampaignmod", "com.seapowermultiplayer.plugin" })
                    if (!(running.Invoke(null, new object[] { id }) is bool ok && ok)) return missing;
                var flags = BindingFlags.Public | BindingFlags.Static;
                var error = plugin.GetProperty("FatalInitError", flags)?.GetValue(null)
                            ?? plugin.GetField("FatalInitError", flags)?.GetValue(null);
                return string.IsNullOrEmpty(error as string) ? null : "Seapower Multiplayer failed to start.";
            }
            catch (Exception) { return missing; }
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
            GuestProjection.UseDirectCommand(sim);
            _instance._session = sim;
            _instance._showHost = true;
        }

        private void SwitchSeat(bool guest)
        {
            if (!_practice || _world == null || guest && _guest?.Frame == null) return;
            if (_showGuest != guest) CampaignSession.UI?.InvalidateSharedOrders();
            _showGuest = guest;
            _world.RemoteSeat = guest ? _guest : null;
            _world.GuestView = guest;
            _world.SubmitOrder = guest ? (Action<MapRequest>)Submit : null;
            _world.GuestSeat = guest ? (Func<int, bool>)Unavailable : _host.Reserved;
            _open = !guest;
            CancelInput();
        }

        private bool Unavailable(int id) => _guest == null || _guest.Frozen ||
            (_guest.Frame?.Find(id)?.Controllable != true && _guest.Frame?.Air?.Pending.Any(p => p.Id == id) != true);

        private void UpdateDisplay()
        {
            if (_loading || _leaving || Tactical || _guest?.Frame == null || _guest.Frozen) return;
            var view = _guest.Frame;
            if (view.Phase == "Battle")
            {
                if (CampaignSession.Active && CampaignSession.GuestDisplay)
                    StartCoroutine(LeaveDisplay());
                return;
            }
            if (_projection == null)
            {
                if (CampaignSession.Sim != null || _joining == null || view.Campaign != _joining.Id)
                    throw new InvalidOperationException("Unexpected guest session.");
                _loading = true;
                _open = false;
                _projection = new GuestProjection();
                CampaignSession.Display(_joining, _guest, _projection, Unavailable, Submit, failed =>
                {
                    _loading = false;
                    if (failed != null) Close(failed);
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
            yield return CampaignSession.LeaveForBattle(false);
            _projection = null;
            _leaving = false;
            _notice = "Use Ctrl + F9 to join your host in battle.";
            _open = true;
        }

        private void SeatPanel(MapFrame frame)
        {
            if (frame.Phase == "Battle")
            {
                GUILayout.Label("The host is in battle. Use Ctrl + F9 to join the tactical session.");
                return;
            }
            GUILayout.Label("Theatre Commander   /   Guest");
            GUILayout.Label(_guest.Frozen ? "Waiting for a fresh map" : $"Last map update   /   {_guest.Age} ms ago");
            GUILayout.Label("Fleet   /   " + (frame.Find(frame.Assigned)?.Name ?? "Awaiting assignment"));
            GUILayout.Label("Air   /   " + (frame.Air?.Name ?? "Awaiting assignment"));
            GUILayout.Label("Select your assigned forces on the campaign map or in Formation Manager.");
            if (_exercise != null && frame.Phase == "Map" && _minutes == 0 && Button("Advance local test by 20 minutes"))
            {
                _minutes = 20;
                _open = false;
            }
            if (Button("Pause campaign")) Submit(_guest.Request("pause"));
            if (frame.Phase == "Ready" && CampaignSession.Active && !_guest.Frozen && Button("Ready to resume")) Submit(_guest.Request("ready"));
            if (frame.Air?.Field != null && frame.Air.Squadron == 0)
            {
                GUILayout.Label($"Airfield reserve   {frame.Air.Reserve:P0}");
                GUILayout.BeginHorizontal();
                int percent = (int)Math.Round(frame.Air.Reserve * 100);
                if (Button("Reserve −5%")) CampaignSession.Sim?.Forward("air-reserve", count: Math.Max(0, percent - 5));
                if (Button("Reserve +5%")) CampaignSession.Sim?.Forward("air-reserve", count: Math.Min(100, percent + 5));
                GUILayout.EndHorizontal();
            }
            if (_practice && Button("Return to host panel    Ctrl + G")) SwitchSeat(false);
        }

        private void Status()
        {
            if (!Guest || !CampaignSession.Active || _guest?.Frame == null || Tactical || _open) return;
            var f = _guest.Frame;
            var text = _guest.Frozen ? "Synchronizing..." : f.Phase == "Ready" ? "Ready to resume?   Ctrl + F6" :
                f.Phase != "Map" ? "Waiting for host" : Time.unscaledTime < _until ? _status :
                (f.Find(f.Assigned)?.Name ?? "Awaiting assignment") + (f.Air != null ? "   /   " + f.Air.Name : "");
            GUI.Box(new Rect(Screen.width / 2f - 235, 65, 470, 25),
                "GUEST   ·   " + (f.Paused ? "Paused" : "×" + f.Speed) + "   ·   " + text + "   ·   Ctrl + F6");
        }
    }
}
