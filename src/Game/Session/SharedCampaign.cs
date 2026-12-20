using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using SeaPower;
using SeapowerUI.ViewModels;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DynamicCampaignMod.Game.Session
{
    // Lives across campaign and mission scene changes. The guest never starts a second simulation.
    internal sealed partial class SharedCampaign : MonoBehaviour
    {
        private const int Port = 47851;
        private static SharedCampaign _instance;
        private CampaignSim _world;
        private MapConnection _wire, _practicePeer;
        private bool _practice, _showGuest;
        private CampaignLink _host;
        private MapClient _guest;
        private readonly MapUpdates _publisher = new MapUpdates();
        private bool _recovering;
        private string _address = "127.0.0.1", _invite = "", _notice = "";
        private bool _open, _waitReady, _wasBattle, _wasConnected, _pause;
        private float _nextFrame;
        private int _leftFrame = -1;
        private string _pressed;
        private Rect _panel;
        private BattleMode _mode;

        private static string Version => MapCompatibility.Version(BuildInfo.SourceFingerprint,
            typeof(GameTime).Module.ModuleVersionId, Loaded("SeaPowerKeel").ManifestModule.ModuleVersionId,
            Loaded("SeapowerMultiplayer").ManifestModule.ModuleVersionId);

        private static bool Tactical => Battle.BattleSession.Active || SceneManager.GetSceneByBuildIndex(2).isLoaded;
        public static BattleMode Mode => _instance != null && CampaignSession.Sim != null &&
            _instance._world == CampaignSession.Sim && _instance._world.State.Mode == CampaignMode.TheatreCommander
                ? _instance._mode : BattleMode.Solo;
        public static bool Reserved(int id) => Guest && _instance.Unavailable(id);
        public static bool Hosting => _instance != null && _instance._host != null && _instance._world == CampaignSession.Sim;
        public static bool BlockFastForward => Guest || Hosting || Battle.BattleSession.NeedsRecovery(CampaignSession.Sim)
            || Battle.BattleSession.NeedsVerifiedSave(CampaignSession.Sim);

        public static void AwaitGuest()
        {
            if (!Hosting) return;
            _instance._waitReady = true;
            if (_instance._practice) _instance.SwitchSeat(true);
            _instance._open = true;
            _instance._nextFrame = 0;
            GameClock.StartPaused();
        }

        public static bool GuardClock()
        {
            if (Battle.BattleSession.NeedsVerifiedSave(CampaignSession.Sim) || Battle.BattleSession.NeedsRecovery(CampaignSession.Sim))
            {
                if (!GameTime.IsPaused()) GameClock.StartPaused();
                return true;
            }
            if (!Hosting) return false;
            if (_instance._waitReady || _instance._pause || !_instance._wire.Connected)
            {
                if (!GameTime.IsPaused()) GameClock.StartPaused();
                _instance._pause = false;
                return true;
            }
            if (!GameTime.IsPaused() && GameTime.TimeCompression > 100) GameTime.SetTimeCompression(100f);
            return GameTime.IsPaused();
        }

        private void Awake() => _instance = this;
        private void OnDestroy()
        {
            Close("");
            _creating?.Dispose();
            _steamInvites?.Dispose();
            if (_instance == this) _instance = null;
        }

        private void Close(string message)
        {
            if (_practice) SwitchSeat(false);
            _guest?.Disconnect();
            if (CampaignSession.GuestDisplay || _session != null || _projection != null) _joining = null;
            _projection = null;
            if (CampaignSession.GuestDisplay && CampaignSession.Active && !_leaving && !Tactical)
            {
                _leaving = true;
                CampaignSession.EndCampaign();
            }
            if (_host != null && CampaignSession.Active && !Tactical) GameClock.StartPaused();
            _exercise?.Dispose();
            _exercise = null;
            _training = null;
            _practiceWorld = null;
            ReleaseParty();
            _steamRequests?.Dispose();
            _steamRequests = null;
            _steamSession = null;
            _wire?.Dispose();
            _practicePeer?.Dispose();
            _practicePeer = null;
            _practice = _showGuest = false;
            _wire = null;
            CancelInput();
            _stationsScroll = Vector2.zero;
            _guest = null;
            _publisher.Reset();
            _recovering = false;
            _host = null;
            _world = null;
            _mode = BattleMode.Solo;
            _invite = "";
            _waitReady = _wasBattle = _wasConnected = _pause = false;
            _notice = message;
            _open = _session != null || _joining != null || _pending != null;
        }

        private void Connect(bool host, bool practice = false, CampaignInvite steam = null)
        {
            if (_requested != null || _wire != null) return;
            try
            {
                if (Requirements() is string why) throw new InvalidOperationException(why);
                if (host)
                {
                    _world = CampaignSession.Sim;
                    if (_session != _world || !CampaignSession.Active || _world?.State.Mode != CampaignMode.TheatreCommander)
                        throw new InvalidOperationException("Start Theatre Commander first.");
                    GameClock.StartPaused();
                    _practice = practice;
                    string campaign = _world.State.Definition.FilePath;
                    string terrain = GameFiles.HeightmapPath();
                    _wire = steam == null
                        ? MapConnection.Host(practice ? "127.0.0.1" : _address.Trim(), practice ? 0 : Port, Version,
                            () => MapCompatibility.Fingerprint(campaign, terrain))
                        : OpenSteam(steam, true, campaign, terrain);
                    _host = new CampaignLink(_world);
                    _mode = BattleMode.Cooperative;
                }
                else
                {
                    if (CampaignSession.Sim != null) throw new InvalidOperationException("Join from the main menu.");
                    if (_joining == null) throw new InvalidOperationException("Select Multiplayer on the campaign page first.");
                    string campaign = _joining.FilePath;
                    string terrain = GameFiles.HeightmapPath();
                    _wire = steam == null
                        ? MapConnection.Join(_address.Trim(), Port, _invite, Version,
                            digest => MapCompatibility.Fingerprint(campaign, terrain) == digest)
                        : OpenSteam(steam, false, campaign, terrain);
                    _invite = "";
                    _guest = new MapClient();
                }
                _pending = null;
                _notice = steam == null ? "Waiting for a partner..." :
                    host ? "Steam invitation sent. Waiting for your friend..." : "Connecting through Steam...";
            }
            catch (Exception e) { Close(e.Message); }
        }

        private string Phase()
        {
            if (Tactical || !CampaignSession.Active) return "Battle";
            if (Battle.BattleSession.NeedsVerifiedSave(_world) || Battle.BattleSession.NeedsRecovery(_world)) return "Hold";
            if (_waitReady) return "Ready";
            var ui = CampaignSession.UI;
            if (ui == null || ui.Deploying || ui.Splitting || ui.OutcomeHolds ||
                _world.ClockStopped || _world.State.Decided || FastForwarding.Active) return "Hold";
            return "Map";
        }

        private void Update()
        {
            CheckSteamInvites();
            bool control = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (_leaving && !CampaignSession.GuestDisplay && _wire == null) _leaving = false;
            if (_session != null && _session != CampaignSession.Sim)
            {
                _session = null;
                _showHost = false;
                Close("Shared campaign ended.");
            }
            if (_showHost && CampaignSession.Active && CampaignSession.UI != null)
            {
                _showHost = false;
                _open = true;
                _notice = "Theatre Commander   /   All friendly forces under human control";
            }
            if (_wire == null && _joining != null && CampaignSession.Sim != null && !CampaignSession.GuestDisplay)
            {
                _joining = null;
                _open = false;
            }
            if (_wire == null && !Multiplayer && _joining == null && !_open) return;
            if (!_leaving && !_loading && _wire == null && CampaignSession.GuestDisplay && CampaignSession.Active)
            {
                _leaving = true;
                CampaignSession.EndCampaign();
                return;
            }
            if (control && _practice && !Tactical && _guest?.Frame != null && Input.GetKeyDown(KeyCode.G))
                SwitchSeat(!_showGuest);
            if (_open && !Tactical)
            {
                if (Input.GetMouseButtonUp(0)) _leftFrame = Time.frameCount;
                if (control && _wire == null && Multiplayer && CampaignSession.Active && Input.GetKeyDown(KeyCode.F7))
                    Connect(true, true);
            }
            if (!Tactical && control && Input.GetKeyDown(KeyCode.F6))
            {
                _open = !_open;
                CancelInput();
            }
            if (_world != null && _world != CampaignSession.Sim)
            {
                Close("Campaign changed. Start a new link.");
                return;
            }
            if (_exercise != null && _wire == null)
            {
                if (_exercise.Error != null) { Close(_exercise.Error); return; }
                if (_exercise.Code != null)
                {
                    string file = _joining.FilePath, terrain = GameFiles.HeightmapPath();
                    _wire = MapConnection.Join("127.0.0.1", _exercise.Port, _exercise.Code, Version,
                        digest => MapCompatibility.Fingerprint(file, terrain) == digest);
                    _guest = new MapClient();
                }
            }
            if (_wire == null) return;
            if (_wire.Error != null) { Close(_wire.Error); return; }
            try
            {
                if (_exercise != null) RunExercise();
                if (_practice && _practicePeer == null && _wire.Code != null)
                {
                    string campaign = _world.State.Definition.FilePath;
                    string terrain = GameFiles.HeightmapPath();
                    _practicePeer = MapConnection.Join("127.0.0.1", _wire.Port, _wire.Code, Version,
                        digest => MapCompatibility.Fingerprint(campaign, terrain) == digest);
                    _guest = new MapClient();
                }
                if (_practicePeer?.Error != null) { Close(_practicePeer.Error); return; }
                if (!_wire.Connected) return;
                if (!_wasConnected)
                {
                    _wasConnected = true;
                    _notice = _party != null ? "Private Steam lobby connected" :
                        _steamSession == null ? "Connected" : "Connected via Steam";
                }
                if (!_practice && _guest != null && CampaignSession.Sim != null && !CampaignSession.GuestDisplay) { Close("Left guest map."); return; }
                bool battle = Tactical || (_host != null && !CampaignSession.Active);
                if (_host != null && _wasBattle && !battle)
                {
                    AwaitGuest();
                }
                if (battle != _wasBattle)
                {
                    _nextFrame = 0;
                    if (!battle) _open = true;
                }
                _wasBattle = battle;
                var receiver = _practicePeer ?? (_host == null ? _wire : null);
                if (receiver != null)
                {
                    if (_guest.RecoveryTimedOut) { Close("No fresh map received. Reconnect to the host."); return; }
                    if (_guest.CheckLag() && !_guest.Waiting) RefreshMap(receiver);
                    for (int i = 0; i < 16 && receiver.TryRead(out MapMessage update); i++)
                    {
                        var before = _guest.Frame;
                        if (update.Frame != null && (!_guest.Apply(update) || _guest.Frozen))
                        {
                            if (!_guest.Waiting) RefreshMap(receiver);
                            continue;
                        }
                        if (update.Frame != null)
                        {
                            if (_recovering) _notice = "Map synchronized";
                            _recovering = false;
                            var view = _guest.Frame;
                            if (view.Phase == "Ready" && before?.Phase != "Ready") _open = true;
                            if (before == null || view.PhaseId != before.PhaseId)
                            {
                                CancelInput();
                                if (Guest) CampaignSession.UI?.InvalidateSharedOrders();
                            }
                        }
                        if (update.Reply != null)
                        {
                            _notice = _status = update.Reply.Error ?? "Order accepted";
                            _until = Time.unscaledTime + 3;
                        }
                    }
                }
                if (_host == null) { TickParty(_guest.Frame); UpdateDisplay(); return; }
                if (_practice && _showGuest && !battle && Phase() == "Hold")
                {
                    SwitchSeat(false);
                    _open = false;
                }
                for (int i = 0; i < 16 && _wire.TryRead(out MapMessage packet); i++)
                {
                    if (packet.Resync) { _publisher.Reset(packet.SyncId); _nextFrame = 0; continue; }
                    var request = packet.Request;
                    if (request == null || request.Session != _host.Session) continue;
                    var reply = _host.Handle(request, Phase(), () => _pause = true, () => _waitReady = false);
                    _wire.Send(new MapMessage { Reply = reply });
                    _nextFrame = 0;
                }
                if (_host != null && Time.unscaledTime >= _nextFrame)
                {
                    _nextFrame = Time.unscaledTime + (battle ? 2f : 0.2f);
                    var frame = _host.Capture(Phase(), battle || GameTime.IsPaused(), battle ? 0 : GameTime.TimeCompression);
                    TickParty(frame);
                    _wire.Send(_publisher.Publish(frame));
                }
            }
            catch (Exception e) { Close("Shared map stopped: " + e.GetType().Name); }
        }

        private void RefreshMap(MapConnection receiver)
        {
            _recovering = true;
            _notice = "Refreshing the campaign picture...";
            CancelInput();
            if (Guest) CampaignSession.UI?.InvalidateSharedOrders();
            receiver.Send(_guest.RequestRefresh());
        }

        private void CancelInput()
        {
            _pressed = null;
            _leftFrame = -1;
        }

        public static bool PanelHit => _instance != null && _instance._open && _instance._panel.Contains(
            new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y));


        // The campaign map can consume mouse events before IMGUI. Match the release to the
        // rectangle actually drawn and dispatch only once at repaint.
        private bool Button(string caption, params GUILayoutOption[] options)
        {
            bool clicked = GUILayout.Button(caption, options);
            if (clicked || Event.current.type == EventType.Repaint && _leftFrame == Time.frameCount &&
                GUILayoutUtility.GetLastRect().Contains(Event.current.mousePosition))
            {
                _leftFrame = -1;
                _pressed = caption;
            }
            if (Event.current.type != EventType.Repaint || _pressed != caption) return false;
            _pressed = null;
            return true;
        }

        private void OnGUI()
        {
            Status();
            if (!_open || Tactical || _loading || _leaving) return;
            if (!CampaignSession.Active && !Singleton<MenuSystemViewModel>.InstanceExists()) return;
            GUI.depth = -1000;
            _panel = new Rect((Screen.width - 490) / 2f, 88, 490, Mathf.Min(_wire == null ? 410 : 520, Screen.height - 100));
            Fill(_panel, new Color(0.055f, 0.1f, 0.145f, 1));
            Fill(new Rect(_panel.x, _panel.y, _panel.width, 3), new Color(0.96f, 0.62f, 0.17f));
            GUILayout.BeginArea(_panel, GUI.skin.box);
            GUILayout.BeginHorizontal();
            GUILayout.Label("CAMPAIGN MULTIPLAYER    /    Ctrl + F6");
            if (Button("Hide", GUILayout.Width(80))) { _open = false; if (_wire == null && _exercise == null) _joining = null; CancelInput(); }
            GUILayout.EndHorizontal();
            if (_wire == null)
                GUILayout.Label($"{MapCompatibility.Protocol}   /   Source {BuildInfo.SourceFingerprint.Substring(0, 12)}");
            GUILayout.Label(_notice);
            if (CampaignSession.Active && Battle.BattleSession.NeedsVerifiedSave(CampaignSession.Sim) &&
                Button("Retry post-battle save"))
                Saves.AfterBattle("shared encounter", CampaignSession.Sim.State.Now);
            if (_requested != null)
            {
                if (Button("Cancel lobby setup")) { _requested = null; _notice = "Lobby setup cancelled."; }
            }
            else if (_exercise != null && _wire == null)
            {
                if (Button("Cancel local test")) Close("Test cancelled.");
            }
            else if (_wire == null && ConnectionOptions())
            {
                SteamPanel();
            }
            else if (_wire == null)
            {
                GUILayout.Label("Private LAN address of the host   /   TCP " + Port);
                _address = GUILayout.TextField(_address, 45);
                if (CampaignSession.Active)
                {
                    if (CampaignSession.Sim?.State.Mode == CampaignMode.TheatreCommander)
                    {
                        if (Button("Host shared campaign")) Connect(true);
                        if (Button("Test with a local guest    Ctrl + F7")) Connect(true, true);
                        GUILayout.Space(15);
                        GUILayout.Label("Battle only   /   " + _mode);
                        GUILayout.Label("Load the battle, pause and invite via Ctrl + F9. Select the same tactical mode on both PCs.");
                        GUILayout.BeginHorizontal();
                        foreach (BattleMode mode in Enum.GetValues(typeof(BattleMode)))
                            if (Button(mode.ToString()) && Requirements() == null) { _mode = mode; _world = CampaignSession.Sim; }
                        GUILayout.EndHorizontal();
                    }
                    else GUILayout.Label("Use Theatre Commander to host a campaign.");
                }
                else
                {
                    GUILayout.Label("Invitation code");
                    _invite = GUILayout.TextField(_invite, 100);
                    if (Button("Paste invitation")) _invite = GUIUtility.systemCopyBuffer?.Trim() ?? "";
                    if (Button("Join campaign")) Connect(false);
                    if (Button("Test guest view locally")) StartExercise();
                }
            }
            else
            {
                if (_guest?.Frame != null && (_host == null || _showGuest))
                    SeatPanel(_guest.Frame);
                else if (_host != null)
                {
                    if (!_wire.Connected && _steamSession != null)
                        GUILayout.Label("Only the selected Steam friend can join. Disconnect to cancel the invitation.");
                    else if (!_wire.Connected)
                    {
                        GUILayout.Label("Send this private code to one trusted player.");
                        if (Button("Copy invitation") && _wire.Code != null)
                            GUIUtility.systemCopyBuffer = _wire.Code;
                        GUILayout.TextField(_wire.Code ?? "Preparing invitation...");
                    }
                    else
                    {
                        GUILayout.Label(_waitReady ? "Waiting for guest readiness." : "Both players command all friendly groups and aircraft.");
                        if (_practice && _guest?.Frame != null && Button("Use guest controls    Ctrl + G")) SwitchSeat(true);
                        GUILayout.Label("Select units on the globe or open Formation Manager or Air Ops. The host manages time, saves and encounters.");
                        GUILayout.Label(_party != null && !_manualBattle
                            ? "Steam lobby retained. Battles connect automatically after loading."
                            : "Live battles use the separate tactical mod. Invite after loading the mission.");
                    }
                }
                if (Button("Disconnect")) Close("Disconnected");
            }
            GUILayout.EndArea();
        }

        private void Submit(MapRequest order)
        {
            if (order == null) return;
            _notice = _status = "Waiting for host";
            _until = Time.unscaledTime + 3;
            (_practicePeer ?? _wire).Send(new MapMessage { Request = order });
        }

        private static void Fill(Rect area, Color color)
        {
            var old = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = old;
        }

    }
}
