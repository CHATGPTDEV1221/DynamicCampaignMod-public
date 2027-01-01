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
        private static SharedCampaign _instance;
        private CampaignSim _world;
        private MapConnection _wire;
        private CampaignLink _host;
        private MapClient _guest;
        private readonly MapUpdates _publisher = new MapUpdates();
        private bool _recovering;
        private string _notice = "";
        private string _disconnect;
        private bool _abandonedDisplay, _uncertainJoin;

        private bool MayRestoreMenu()
        {
            if (!_abandonedDisplay || !CampaignSession.GuestBlank) return false;
            try
            {
                var api = Battles;
                return CampaignJoin.MayRestoreMenu(_abandonedDisplay, CampaignSession.GuestBlank, _uncertainJoin,
                    !CanJoinCampaign || CampaignSession.InCampaignScene, _pending != null,
                    api.Current && !api.Running && !api.Busy && !api.Live && !api.Recovering && api.Lobby == 0);
            }
            catch (Exception) { return false; }
        }
        private Vector2 _panelScroll;
        private bool _degraded;
        private long _sendAfter;
        private bool _waitReady, _wasBattle, _wasConnected;
        private bool _open
        {
            get => _click.Visible;
            set
            {
                if (_click.Visible == value) return;
                _click.Show(value, Time.frameCount);
                _keyboard = 0;
            }
        }
        private Func<long> _clock = MapClient.Milliseconds;
        private CampaignTiming.Publications _publications = new CampaignTiming.Publications();
        private long _nextDrawings;
        internal int ReceiveBudgetMs = 4;
        private long _lastReceive;
        private const string MapSynchronized = "Map synchronized";
        private readonly PanelPress _click = new();
        private Vector2 _pointer;
        private int _keyboard, _keyboardRevision;
        private Rect _panel;
        private BattleMode _mode;

        private static string Version => MapCompatibility.Version(BuildInfo.SourceFingerprint,
            typeof(GameTime).Module.ModuleVersionId, Loaded("SeaPowerKeel").ManifestModule.ModuleVersionId,
            Loaded("SeapowerMultiplayer").ManifestModule.ModuleVersionId);

        private static bool BattleScene => SceneManager.GetSceneByBuildIndex(2).isLoaded;
        private static bool Tactical => Battle.BattleSession.Active || BattleScene;
        public static BattleMode Mode => _instance != null && CampaignSession.Sim != null &&
            _instance._world == CampaignSession.Sim && _instance._world.State.Mode == CampaignMode.TheatreCommander
                ? _instance._mode : BattleMode.Solo;
        public static bool Reserved(int id) => Guest && _instance.Unavailable(id);
        internal static CampaignLink HostLink => Hosting ? _instance._host : null;
        internal static bool CanFinishGuestDecision(CampaignLink host) => host != null && host == HostLink && !host.Joining &&
            !_instance._manualBattle && _instance._wire?.Connected == true && _instance._wire.Error == null &&
            !_instance._pairing.Suspended && _instance.VerifyPairing(commands: true) && host == HostLink && !host.Joining;
        public static bool Hosting => _instance != null && _instance._host != null && _instance._world == CampaignSession.Sim;
        public static bool BlockFastForward => Guest || SharedRecovery.OwnsCampaign(CampaignSession.Sim) || Hosting || Battle.BattleSession.NeedsRecovery(CampaignSession.Sim)
            || Battle.BattleSession.NeedsVerifiedSave(CampaignSession.Sim);

        internal static CampaignPause NetworkPause()
        {
            var link = _instance;
            if (link == null) return CampaignPause.None;
            if (link._pairing.Suspended) return CampaignPause.Lobby;
            if (link._requested != null || link._wire != null && !link._wire.Connected) return CampaignPause.Connecting;
            if (link._waitReady) return link._lastBattle != 0 && !link._manualBattle
                ? CampaignPause.Returning : CampaignPause.Return;
            if (link._host?.Joining == true) return CampaignPause.Sync;
            return CampaignPause.None;
        }

        public static void AwaitGuest()
        {
            if (!Hosting) return;
            _instance._waitReady = true;
            _instance._open = true;
            _instance._publications.Force();
            GameClock.StartPaused();
        }

        private void HoldForDisplay(long sync)
        {
            _host.ResumePair(_publisher, sync);
            _publications.Force();
            if (!Tactical && CampaignSession.Active) GameClock.StartPaused();
            _notice = "Campaign paused. Waiting for the guest to display the latest map.";
        }

        private int _skipStepFrame = -1;
        private bool DisplayOverdue()
        {
            if (_host == null) return false;
            _host.TrackMapTime(!Tactical && CampaignSession.Active && Phase() == "Map");
            if (!_host.DisplayStalled) return false;
            _skipStepFrame = Time.frameCount;
            return true;
        }

        public static bool GuardClock()
        {
            if (CampaignSession.Loading || CampaignSession.Interrupted ||
                Battle.BattleSession.NeedsVerifiedSave(CampaignSession.Sim) || Battle.BattleSession.NeedsRecovery(CampaignSession.Sim) ||
                SharedRecovery.OwnsCampaign(CampaignSession.Sim) &&
                SharedClock.Ending(CampaignSession.Sim.State, CampaignSession.UI?.VictoryOpen == true))
            {
                if (!GameTime.IsPaused()) GameClock.StartPaused();
                return true;
            }
            if (!Hosting && _instance?._requested == null) return false;
            // The network update checks queued proofs before requesting a new
            // baseline. Whichever update runs first, discard this frame's time.
            if (_instance.DisplayOverdue() || _instance._skipStepFrame == Time.frameCount) return true;
            if (_instance._requested != null || _instance._pairing.Suspended || _instance._waitReady || _instance._host?.Joining == true ||
                _instance._wire?.Connected != true)
            {
                if (!GameTime.IsPaused()) GameClock.StartPaused();
                return true;
            }
            if (!GameTime.IsPaused() && GameTime.TimeCompression > 100) GameTime.SetTimeCompression(100f);
            return GameTime.IsPaused();
        }

        private void Awake()
        {
            _instance = this;
            SceneManager.sceneLoaded += ObserveScene;
            SceneManager.sceneUnloaded += ReleaseScene;
        }

        private void ObserveScene(Scene scene, LoadSceneMode mode)
        {
            if (scene.buildIndex == 2) _mission?.Opened(scene.handle);
        }

        private void ReleaseScene(Scene scene)
        {
            if (scene.buildIndex == 2) _mission?.Closed(scene.handle);
        }
        private void OnDestroy()
        {
            SceneManager.sceneLoaded -= ObserveScene;
            SceneManager.sceneUnloaded -= ReleaseScene;
            Close("");
            ForgetCreation();
            if (_instance == this) _instance = null;
        }

        internal static void LeaveGuest(CampaignSim sim)
        {
            if (_instance != null && sim?.GuestView == true && sim == CampaignSession.Sim &&
                _instance._guest != null && sim.RemoteSeat == _instance._guest)
                _instance.Close("Disconnected");
        }

        internal static void LeaveForReload()
        {
            if (_instance == null) return;
            _instance._showHost = false;
            _instance._session = null;
            _instance._pending = null;
            _instance._joining = null;
            _instance.Close("");
        }

        private void Close(string message)
        {
            WithdrawMapReady();
            if (_guest != null && message.Length != 0)
            {
                _abandonedDisplay = (_openedMap || _loading) && (_mapExit != null || !CampaignSession.Active);
                _uncertainJoin = _mission != null && !_mission.Released;
                int pending = _guest.Pending.Feedback.Outstanding;
                string reason = message switch
                {
                    "Disconnected" or "Campaign disconnected." => "You left the campaign.",
                    "Link too slow. Reconnect to refresh the map." or "Campaign queue full. Reconnect to refresh." or
                    "No fresh map received. Reconnect to the host." => "The campaign connection stalled.",
                    "Campaign or terrain mismatch." => "Campaign data or terrain differs.",
                    "Lobby membership changed. Reconnect the campaign." => "The original Steam lobby could not be verified.",
                    "Campaign protocol differs. Update DCM on both PCs." or "DCM sources differ. Rebuild the same revision in Release mode." or
                    "Sea Power builds differ." or "Keel builds differ." or "Seapower Multiplayer builds differ." => message,
                    "The guest map could not start. Check the local campaign files." => "Guest map loading failed.",
                    "Return to the main menu and accept a new invitation." => "The game changed screens during connection.",
                    "The guest campaign map could not close." => message,
                    "Invitation expired." => "This invitation expired before the map opened.",
                    _ => "The host left or the campaign connection closed."
                };
                _disconnect = reason + " The host keeps campaign progress. Request another invite to rejoin." +
                    (pending == 0 ? "" : $" Review {pending} unconfirmed orders before issuing them again.");
                message = _disconnect;
            }
            _guest?.Disconnect();
            _loading = false;
            if (_guest != null || CampaignSession.GuestDisplay || _session != null || _projection != null) _joining = null;
            _projection = null;
            _entry = null;
            _openedMap = false;
            if (CampaignSession.GuestDisplay && CampaignSession.Active && !_leaving && !_loading &&
                !CampaignSession.Loading && !CampaignSession.Interrupted && !Tactical)
            {
                _leaving = true;
                CampaignSession.EndCampaign();
            }
            if (_host != null && CampaignSession.Active && !Tactical) GameClock.StartPaused();
            ReleaseParty();
            _steamRequests?.Dispose();
            _steamRequests = null;
            _steamSession = null;
            _wire?.Dispose();
            _wire = null;
            CancelInput();
            _guest = null;
            _publisher.Reset();
            _publications = new CampaignTiming.Publications();
            _recovering = _degraded = false;
            _lastReceive = 0;
            _skipStepFrame = -1;
            _sendAfter = 0;
            _host = null;
            _world = null;
            _mode = BattleMode.Solo;
            _waitReady = _wasBattle = _wasConnected = false;
            _notice = message;
            _open = _session != null || _joining != null || _pending != null || _disconnect != null;
        }

        private void Connect(bool host, CampaignInvite steam)
        {
            if (_requested != null || _wire != null) return;
            try
            {
                if (Requirements() is string why) throw new InvalidOperationException(why);
                _disconnect = null;
                _abandonedDisplay = _uncertainJoin = false;
                if (host)
                {
                    _world = CampaignSession.Sim;
                    if (_session != _world || !CampaignSession.Active || _world?.State.Mode != CampaignMode.TheatreCommander)
                        throw new InvalidOperationException("Start Theatre Commander first.");
                    GameClock.StartPaused();
                    _wire = OpenSteam(steam, true, _world.State.Definition.FilePath, GameFiles.HeightmapPath());
                    _host = new CampaignLink(_world);
                    _host.WaitForDisplay();
                    _mode = BattleMode.Cooperative;
                }
                else
                {
                    if (CampaignSession.Sim != null) throw new InvalidOperationException("Join from the main menu.");
                    if (_joining == null) throw new InvalidOperationException("The invited campaign is unavailable on this PC.");
                    _wire = OpenSteam(steam, false, _joining.FilePath, GameFiles.HeightmapPath());
                    _entry = _pending;
                    _guest = new MapClient(_clock);
                }
                _pending = null;
                _notice = host ? "Steam invitation sent. Waiting for your friend..." : "Connecting through Steam...";
            }
            catch (Exception e) { Close(e.Message); }
        }

        private string Phase()
        {
            if (Tactical || !CampaignSession.Active) return "Battle";
            if (CampaignSession.Loading || CampaignSession.Interrupted) return "Hold";
            if (Battle.BattleSession.NeedsVerifiedSave(_world) || Battle.BattleSession.NeedsRecovery(_world)) return "Hold";
            if (_waitReady) return _lastBattle != 0 && !_manualBattle ? "Hold" : "Ready";
            var ui = CampaignSession.UI;
            if (ui == null || ui.Deploying || ui.Splitting || ui.OutcomeHolds ||
                _world.ClockStopped || SharedClock.Ending(_world.State, ui.VictoryOpen) ||
                FastForwarding.Active) return "Hold";
            return "Map";
        }

        private void Update()
        {
            if (_mapExit != null) TickMapExit();
            RetireLobby();
            if (Battle.BattleSession.NeedsRecovery(CampaignSession.Sim))
            {
                if (_wire != null || _session != null || _party != null) LeaveForReload();
                return;
            }
            ObserveTransfer();
            CheckSteamInvites();
            bool control = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (_leaving && _mapExit == null && !CampaignSession.GuestDisplay && _wire == null) _leaving = false;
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
                RefreshFriends();
            }
            if (_wire == null && _session == null && CampaignSession.Sim != null && !CampaignSession.GuestDisplay)
            {
                _joining = null;
                _open = false;
            }
            // A disconnect can arrive after the projection was made but before
            // the scene is active. Never start a second load under the first.
            if (!_leaving && !_loading && !CampaignSession.Loading && !CampaignSession.Interrupted && !Tactical && _wire == null &&
                CampaignSession.GuestDisplay && CampaignSession.Active)
            {
                _leaving = true;
                CampaignSession.EndCampaign();
                return;
            }
            if (_disconnect != null && CampaignSession.Sim != null && !CampaignSession.GuestDisplay)
            {
                _disconnect = null;
                _open = false;
            }
            // Setup checks remain available from the menu without selecting a campaign.
            if (_wire == null && !Multiplayer && _joining == null && !_open && _disconnect == null &&
                !(control && CanJoinCampaign && Singleton<MenuSystemViewModel>.InstanceExists())) return;
            if (_open && !Tactical && !_leaving && !_loading && !CampaignSession.Loading)
                _click.Pointer(Time.frameCount, Input.mousePosition.x, Screen.height - Input.mousePosition.y,
                    Input.GetMouseButtonDown(0), Input.GetMouseButton(0), Input.GetMouseButtonUp(0));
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
            if (_wire == null) return;
            if (_wire.Error != null) { Close(_wire.Error); return; }
            if (_wire.SendAge >= OutboundQueue.FailureMs) { Close("Link too slow. Reconnect to refresh the map."); return; }
            _degraded = _wire.Congested;
            try
            {
                if (!_wire.Connected) return;
                if (!_wasConnected)
                {
                    _wasConnected = true;
                    _notice = "Private Steam lobby connected";
                    if (_guest != null) RefreshMap(_wire);
                }
                if (_guest != null && CampaignSession.Sim != null && !CampaignSession.GuestDisplay) { Close("Left guest map."); return; }
                bool commands = _host != null && _wire.Backlogged;
                if (!VerifyPairing(commands)) return;
                bool battle = Tactical || (_host != null && !CampaignSession.Active);
                if (_host != null && _wasBattle && !battle)
                {
                    AwaitGuest();
                }
                if (battle != _wasBattle)
                {
                    _publications.Force();
                    // The guest opens the lobby automatically at Ready, not while
                    // waiting behind the loading cover for the host to finish.
                    if (!battle && _host != null) _open = true;
                }
                _wasBattle = battle;
                if (_host == null)
                {
                    ReceiveGuest(_wire);
                    return;
                }
                if (_wire.HasRoom && _host.TakeBattleAnswer() is MapReply battleAnswer)
                {
                    _wire.Send(new MapMessage { Reply = battleAnswer });
                    _publications.Force();
                }
                int consumed = 0;
                if (DisplayOverdue())
                {
                    if (commands && !_manualBattle)
                        consumed = _host.DrainDisplayProofs(Phase(), _wire.TakeDisplayProof);
                    if (_host.DisplayStalled) HoldForDisplay(_host.LastSync);
                }
                // If a packet arrived after an empty poll, validate its peer next update.
                for (int i = consumed; commands && i < 16 && _wire.HasRoom && _wire.TryRead(out MapMessage packet); i++)
                {
                    if (packet.Resync)
                    {
                        if (packet.Rejoin) HoldForDisplay(packet.SyncId);
                        else _host.Refresh(_publisher, packet.SyncId);
                        _publications.Force();
                        continue;
                    }
                    if (packet.Report != null)
                    {
                        if (!battle && !_manualBattle) _host.RequestPage(packet.Report);
                        continue;
                    }
                    var request = packet.Request;
                    if (request == null || request.Session != _host.Session) continue;
                    if (_manualBattle)
                    {
                        Close("Lobby membership changed. Reconnect the campaign.");
                        return;
                    }
                    bool wasJoining = _host.Joining;
                    var reply = _host.Handle(request, Phase(), ready: () => _waitReady = false,
                        replacing: CampaignSession.Loading || CampaignSession.Interrupted);
                    if (request.Action == "displayed" && !wasJoining) continue;
                    if (wasJoining && !_host.Joining) _notice = "Guest map synchronized. Resume when ready.";
                    if (reply != null) _wire.Send(new MapMessage { Reply = reply });
                    _publications.Force();
                }
                if (!battle && !_manualBattle && _host.TakePage(_wire.HasRoom && !_wire.Congested) is ReportPacket page)
                    _wire.Send(new MapMessage { Report = page });
                long now = _clock();
                bool paused = battle || GameTime.IsPaused();
                // A full snapshot following a refresh, or a phase change, is a barrier.
                // Deferring capture here leaves the delta publisher on the last enqueued revision.
                bool barrier = _publisher.Latest == null || _publisher.Latest.Phase != Phase();
                if (barrier) _publications.Force();
                if ((barrier || _wire.HasRoom) && (!_degraded || barrier || now >= _sendAfter) &&
                    _publications.Due(now, _host.PublicationIntervalMs(now, battle, paused)))
                {
                    if (!battle && now >= _nextDrawings)
                    {
                        _nextDrawings = now + 1000;
                        UI.Map.DrawingTools.Snapshot(_world.State);
                    }
                    var frame = _host.Capture(Phase(), paused, battle ? 0 : GameTime.TimeCompression,
                        Battle.BattleSession.SharedAttempt);
                    frame.MissionLoaded = battle && _lastBattle == frame.PhaseId &&
                        _party?.Mission == BattleParty.Transfer.Loaded;
                    if (_publisher.Publish(frame, now, _wire.TrySend) == null) return;
                    _sendAfter = now + 500;
                }
                // The tactical listener and transfer can become ready between map updates.
                // TickParty has its own throttle and needs only the last published phase.
                TickParty(_publisher.Latest);
            }
            catch (System.IO.InvalidDataException e) when (e.Message == MapTransport.TooLarge)
            {
                Close(MapTransport.TooLarge);
            }
            catch (Exception e) { Close("Shared map stopped: " + e.GetType().Name); }
        }

        private void ReceiveGuest(MapConnection receiver)
        {
            if (_guest.RetryDue || _guest.CheckLag() && !_guest.Waiting) RefreshMap(receiver);
            long start = _clock();
            long queueAge = receiver.QueueAge;
            int budget = CampaignTiming.DrainBudget(ReceiveBudgetMs, _lastReceive == 0 ? 0 : start - _lastReceive, queueAge);
            _lastReceive = start;
            if (!_guest.Waiting && queueAge >= MapClient.StaleMilliseconds && !Tactical)
                RefreshMap(receiver, rejoin: _guest.Frame?.Phase == "Map");
            for (int i = 0; CampaignTiming.CanDrain(i, _clock() - start, budget) &&
                receiver.TryRead(out MapMessage update); i++)
            {
                if (update.Report != null)
                {
                    _guest.Reports.Receive(update.Report, update.Arrived);
                    continue;
                }
                if (update.Reply != null)
                {
                    if (_guest.Pending.Receive(update.Reply)) RefreshMap(receiver);
                    continue;
                }
                if (update.Frame == null) continue;
                var before = _guest.Frame;
                if (!_guest.Apply(update) || _guest.Frozen)
                {
                    if (!_guest.Waiting) RefreshMap(receiver);
                    continue;
                }
                var view = _guest.Frame;
                if (before == null || view.PhaseId != before.PhaseId)
                {
                    if (view.Phase == "Ready") _open = true;
                    CancelInput();
                    if (Guest) CampaignSession.UI?.InvalidateSharedOrders();
                    break; // Present a phase change before consuming its successors.
                }
            }
            if (CampaignSession.Active && !_loading && !_leaving && !Tactical)
                _guest.Reports.Expire(_clock());
            if (_guest.RecoveryTimedOut) { Close("No fresh map received. Reconnect to the host."); return; }
            _guest.Backlogged = receiver.Backlogged;
            if (_guest.Backlogged && _guest.WithdrawDeployment() is MapRequest withdrawal)
                receiver.Send(new MapMessage { Request = withdrawal });
            if (_withdrawAttempts != 0 || !_guest.InputReady || _loading || _leaving || CampaignSession.Loading)
                WithdrawMapReady();
            // A stuck Steam advertisement must not authorize this deployment.
            // A fresh sync changes the host's expected key once, even if the
            // lobby keeps returning the old metadata. Never interrupt a battle.
            if (_withdrawAttempts == ReadinessLimit && _announcedSync == _guest.PresentedSync &&
                _guest.InputReady && _guest.Frame.Phase == "Hold" && !_manualBattle && !Tactical &&
                !_loading && !_leaving && !CampaignSession.Loading)
                RefreshMap(receiver);
            if (_guest.Frozen) return;
            if (!_openedMap && !_loading && !CampaignSession.GuestDisplay)
            {
                if (_entry == null || _entry.Expired(_clock())) { Close("Invitation expired."); return; }
                if (!SafeEntry)
                {
                    if (Tactical || CampaignSession.Active || CampaignSession.InCampaignScene || CampaignSession.Interrupted)
                        Close("Return to the main menu and accept a new invitation.");
                    else { _notice = ReturnForInvite; _open = true; }
                    return;
                }
            }
            TickParty(_guest.Frame);
            try { UpdateDisplay(); }
            catch (System.IO.InvalidDataException)
            {
                _guest.ProjectionFailed();
                if (_guest.RecoveryTimedOut) { Close("Repeated invalid campaign pictures. Reconnect to the host."); return; }
                RefreshMap(receiver);
                _notice = "Campaign picture rejected. Requesting a clean snapshot.";
                return;
            }
        }

        // The driver can run before or after the network update. Only finish
        // the exact picture it just mirrored, never a newer decoded frame.
        internal static void GuestDisplayComplete(MapFrame frame, bool shown, bool attempted)
        {
            var link = _instance;
            if (link == null || frame == null || frame.Phase == "Battle" || link._guest?.Frame != frame ||
                link._loading || link._leaving || !Guest || !CampaignSession.Active || CampaignSession.Loading ||
                Tactical || link._pairing.Suspended || link._wire?.Connected != true || link._wire.Error != null ||
                link._projection?.AppliedRevision != frame.Revision || link._guest.CheckLag()) return;
            try { link.FinishGuestDisplay(link._wire, frame, shown, attempted); }
            catch (Exception e) { link.Close("Shared map stopped: " + e.GetType().Name); }
        }

        private void FinishGuestDisplay(MapConnection receiver, MapFrame frame, bool shown, bool attempted)
        {
            if (!_guest.Displayed(frame, shown, attempted))
            {
                WithdrawMapReady();
                if (_guest.WithdrawDeployment() is MapRequest withdrawal)
                    receiver.Send(new MapMessage { Request = withdrawal });
                if (_guest.TryDisplayRepair()) RefreshMap(receiver);
                return;
            }
            _openedMap = true;
            _entry = null;
            string visibleDeployment = AnnounceMapReady();
            if (_guest.DisplayAcknowledgement(visibleDeployment) is MapRequest displayed)
                receiver.Send(new MapMessage { Request = displayed });
            if (_recovering && _guest.Synchronized)
            {
                _notice = MapSynchronized;
                _recovering = false;
            }
            if (_guest.Reports.Tick(_guest, _clock()) is ReportPacket query)
                receiver.Send(new MapMessage { Report = query });
            if (!_guest.Backlogged) CampaignSession.Sim.FlushRenames();
            if (_guest.Pending.Tick(frame, _clock(), _guest.PresentedSync, OrderResult)) RefreshMap(receiver);
            else _guest.Routes.Flush(_guest, Submit, error =>
            {
                _guest.Pending.Feedback.Refused(error);
                OrderResult(error);
            });
        }

        private void RefreshMap(MapConnection receiver, bool rejoin = false)
        {
            WithdrawMapReady();
            _recovering = true;
            CancelInput();
            // Keep an active mission draft for deliberate review after repair.
            if (Guest) CampaignSession.UI?.InvalidateSharedOrders(keepMission: true);
            var refresh = _guest.RequestRefresh(rejoin);
            if (refresh == null) return;
            _notice = refresh.Rejoin ? "Asking the host to pause and send a fresh map." : "Refreshing the campaign picture...";
            receiver.Send(refresh);
        }

        private void CancelInput()
        {
            _click.Reset();
            _keyboard = 0;
        }

        public static bool PanelHit => Battle.BattleSession.NeedsRecovery(CampaignSession.Sim) ||
            Battle.BattleSession.NeedsVerifiedSave(CampaignSession.Sim) ||
            _instance != null && _instance._click.OwnsKeys(Time.frameCount) && !Tactical &&
                _instance._click.Covers(Time.frameCount, _instance.PanelBounds(), Input.mousePosition.x,
                    Screen.height - Input.mousePosition.y);

        private PanelPress.Area PanelBounds()
        {
            int width = Mathf.Min(520, Screen.width - 24);
            return new PanelPress.Area((Screen.width - width) / 2f, 88, width,
                Mathf.Min(_wire == null ? 450 : 560, Screen.height - 100));
        }

        internal static int PanelGeneration => _instance?._click.Generation ?? 0;
        internal static bool PanelKeys => _instance != null && _instance._click.OwnsKeys(Time.frameCount) && !Tactical;
        internal static bool DismissPanel()
        {
            if (!PanelKeys) return false;
            _instance._open = false;
            return true;
        }


        private void OnApplicationFocus(bool focused)
        {
            if (!focused) CancelInput();
        }

        // Translate each nested layout rectangle into the same coordinates
        // as the hardware pointer, then clip it at the end of its scroll view.
        private PanelPress.Area LastArea()
        {
            var rect = GUILayoutUtility.GetLastRect();
            Vector2 shift = _pointer - Event.current.mousePosition;
            return new PanelPress.Area(rect.x + shift.x, rect.y + shift.y, rect.width, rect.height);
        }

        private bool Button(string caption, GUILayoutOption width = null, int revision = 0,
            [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
        {
            var evt = Event.current;
            bool keyboard = evt.type == EventType.KeyDown || evt.type == EventType.KeyUp;
            bool clicked = width == null ? GUILayout.Button(caption) : GUILayout.Button(caption, width);
            if (keyboard && clicked) { _keyboard = line; _keyboardRevision = revision; }
            if (evt.type != EventType.Repaint) return false;
            var area = LastArea();
            _click.Draw(line, revision, area);
            if (_keyboard == line && _keyboardRevision == revision) { _keyboard = 0; return true; }
            return _click.Activate(Time.frameCount, line, revision, area, _pointer.x, _pointer.y);
        }

        private void OnGUI()
        {
            if (Battle.BattleSession.NeedsRecovery(CampaignSession.Sim) || CampaignSession.Interrupted ||
                CampaignSession.Sim?.Recovery.SaveFailed == true) { CancelInput(); return; }
            bool hostGap = Hosting && Battle.BattleSession.Active && Battle.BattleSession.SharedBattle &&
                _lastBattle == 0 && !CampaignSession.Active && !BattleScene;
            // Display creates the projection before the map scene and UI exist. Cover
            // the whole gap, including the frame after a manual tactical exit.
            bool guestGap = _guest?.Frame != null && !_manualBattle && (_openedMap || _loading || CampaignSession.GuestDisplay) &&
                (_guestExit != null || !Tactical && (_loading || _leaving || CampaignSession.Loading || !CampaignSession.Active));
            if (hostGap || guestGap)
            {
                GUI.depth = -1000;
                Fill(new Rect(0, 0, Screen.width, Screen.height), new Color(0.055f, 0.1f, 0.145f, 1));
                GUI.Box(new Rect((Screen.width - 460) / 2f, Screen.height / 2f - 22, 460, 44),
                    _manualBattle ? _notice : _mission?.Released == true && _guest?.Frame?.Phase == "Battle"
                        ? "Waiting for the host to finish the battle..." : hostGap || _guest?.Frame?.Phase == "Battle"
                        ? "Loading the shared battle..." : "Loading the shared campaign...");
            }
            bool waitingForMap = guestGap && _guest.Frame.Phase != "Battle";
            bool waitingForHost = guestGap && _guest.Frame.Phase == "Battle" && _mission?.Released == true;
            bool quietBattle = _guest?.Frame?.Phase == "Battle" && _guest.Age >= CampaignTiming.ProgressWarningSeconds * 1000;
            if (!waitingForHost && quietBattle && _stall == null && !_manualBattle)
            {
                GUI.depth = -1001;
                GUILayout.BeginArea(new Rect((Screen.width - 490) / 2f, 30, 490, 100), GUI.skin.box);
                GUILayout.Label($"Host game update {_guest.Age / 1000}s ago · Steam link packet {_wire.PacketAge / 1000}s ago.");
                GUILayout.Label("The mission may still be loading. Wait or disconnect the campaign link.");
                bool leave = GUILayout.Button("Disconnect campaign");
                GUILayout.EndArea();
                if (leave) { Close("Campaign disconnected."); return; }
            }
            if (waitingForHost || waitingForMap || _stall != null || _manualBattle && (Tactical || _loading || _leaving))
            {
                GUI.depth = -1001;
                GUILayout.BeginArea(new Rect((Screen.width - 510) / 2f, 30, 510, 118), GUI.skin.box);
                if (waitingForHost)
                    GUILayout.Label("You have left the battle. Waiting for the host to finish the debrief.");
                else if (waitingForMap && _guestExit?.Failed == true && !_guestExit.Retrying && BattleScene)
                {
                    if (CanRetryUnload)
                    {
                        GUILayout.Label("The battle ended but its scene is still open. The host is waiting for your return.");
                        if (GUILayout.Button("Retry mission unload")) _retryUnload = true;
                    }
                    else GUILayout.Label("Mission unload failed. If the scene stays open, disconnect, restart Sea Power and ask for a new invite.");
                }
                else GUILayout.Label(_manualBattle ? _notice : _stall != null ? _stall + ". Wait or disconnect the campaign link."
                    : _guest.Waiting ? "Requesting a fresh map..." : _progress ?? "Preparing the campaign map");
                // Retry only the map request. Never replay a command, start a second
                // mission transfer, or interrupt an active tactical scene.
                if (waitingForMap && _stall != null && !_guest.Waiting && !_loading && !_leaving &&
                    !CampaignSession.Loading && !Tactical && _wire?.Connected == true &&
                    _clock() >= _retryMapAt && GUILayout.Button("Retry map synchronization"))
                {
                    _retryMapAt = _clock() + 5000;
                    RefreshMap(_wire);
                }
                if ((_returnReceipt.Exhausted || _loadedReceipt.Exhausted) && GUILayout.Button("Retry acknowledgement"))
                {
                    _returnReceipt.Reset();
                    _loadedReceipt.Reset();
                }
                bool disconnect = GUILayout.Button("Disconnect campaign");
                GUILayout.EndArea();
                if (disconnect) { Close("Campaign disconnected."); return; }
            }
            if (waitingForMap) return;
            if (!_open || Tactical || _loading || _leaving) return;
            if (!CampaignSession.Active && !Singleton<MenuSystemViewModel>.InstanceExists()) return;
            GUI.depth = -1000;
            var bounds = PanelBounds();
            _panel = new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
            Fill(_panel, new Color(0.055f, 0.1f, 0.145f, 1));
            Fill(new Rect(_panel.x, _panel.y, _panel.width, 3), new Color(0.96f, 0.62f, 0.17f));
            bool repaint = Event.current.type == EventType.Repaint;
            if (repaint)
            {
                _pointer = Event.current.mousePosition;
                _click.Begin((object)_wire ?? (object)_pending ?? _session, _guest?.Frame?.PhaseId ?? 0);
            }
            GUILayout.BeginArea(_panel, GUI.skin.box);
            GUILayout.BeginHorizontal();
            GUILayout.Label("CAMPAIGN MULTIPLAYER    /    Ctrl + F6");
            if (Button("Hide", GUILayout.Width(80))) { _open = false; if (_wire == null) _joining = null; CancelInput(); }
            GUILayout.EndHorizontal();
            int body = _click.Count;
            _panelScroll = GUILayout.BeginScrollView(_panelScroll, GUILayout.Height((int)_panel.height - 55));
            GUILayout.Label($"{MapCompatibility.Protocol}   /   Source {BuildInfo.SourceFingerprint.Substring(0, 12)}");
            if (_install != null)
                GUILayout.Label($"DCM here: {_install}    Other PC: {_otherInstall ?? "checking"}");
            if (_otherInstall != null && _otherInstall != _install)
                GUILayout.Label("Local and Workshop copies can trigger a mod warning. Use the same source on both PCs and compare all enabled mods.");
            if (_disconnect != null && _notice != _disconnect) GUILayout.Label(_disconnect);
            if (_notice != MapSynchronized || _guest?.Synchronized == true) GUILayout.Label(_notice);
            if (_pairing.Suspended) GUILayout.Label("Campaign paused while the original lobby is verified.");
            else if (_degraded) GUILayout.Label("Link delayed. Reducing map traffic until the queue clears.");
            if (_wire == null && _requested == null && Button("Check multiplayer setup")) _notice = Preflight();
            if (_abandonedDisplay && _disconnect != null && CampaignSession.GuestBlank && !CampaignSession.Active)
            {
                if (MayRestoreMenu())
                {
                    if (Button("Return to main menu") && MayRestoreMenu())
                    {
                        CampaignSession.RestoreGuestMenu();
                        _abandonedDisplay = _uncertainJoin = false;
                    }
                }
                else GUILayout.Label(_uncertainJoin
                    ? "The mission may still be loading. If it does not open, restart the game before accepting another invite."
                    : "Waiting for the previous lobby to close. Check Ctrl+F9 if this persists.");
            }
            else if (_disconnect != null && Button("Dismiss connection notice"))
            {
                if (_notice == _disconnect) _notice = "";
                _disconnect = null;
                if (_joining == null && _pending == null) _open = false;
            }
            if (_requested != null)
            {
                if (Button("Cancel lobby setup")) { CancelCreation(); _notice = "Lobby setup cancelled."; }
            }
            else if (_wire == null)
                SteamPanel();
            else
            {
                if (_guest?.Frame != null)
                    SeatPanel(_guest.Frame);
                else if (_host != null && !_wire.Connected)
                    GUILayout.Label("Waiting for the invited guest. Disconnect to cancel.");
                else if (_host != null)
                {
                    GUILayout.Label(_host.Joining ? "Waiting for the guest to confirm the map. Time is paused." :
                        _waitReady ? "Waiting for guest readiness." : "Both players command all friendly groups and aircraft.");
                    if (_host.Joining && Button("Disconnect guest and continue alone")) Close("Continue alone or invite a guest.");
                    GUILayout.Label("Host controls time up to ×100, saves and tactical launch. Both players can answer peace offers.");
                    GUILayout.Label(_manualBattle ? _notice : "Steam lobby connected. Stay in this lobby between battles.");
                }
                if (_wire != null && Button("Disconnect")) Close("Disconnected");
            }
            GUILayout.EndScrollView();
            if (repaint)
            {
                _click.Clip(body, LastArea());
                _click.Clip(0, new PanelPress.Area(_panel.x, _panel.y, _panel.width, _panel.height));
                _click.End();
                _keyboard = 0;
            }
            GUILayout.EndArea();
        }

        private void OrderResult(string error)
        {
            _notice = error == null ? "Order accepted" : error == SharedRecovery.SavePending ? error :
                error == PendingCommands.Unconfirmed ? "Order unconfirmed. Review the map." :
                "Order not applied. Review the unit and the order notices below.";
        }

        private void Submit(MapRequest order)
        {
            if (order == null) return;
            bool busy = _wire?.Connected == true && (!_wire.HasRoom || _guest?.Pending.AtCapacity == true);
            if (_guest == null || _pairing.Suspended || _manualBattle || _wire?.Connected != true || !_guest.InputReady ||
                busy || !_guest.Pending.Track(order, _clock()))
            {
                order.LocalError = _manualBattle ? "Reconnect the campaign." :
                    busy ? "Order not sent. Wait for queued orders to finish." : "Waiting for a current campaign picture.";
                _guest?.Pending.Feedback.Refused((order.Label ?? order.Action) + " · " + order.LocalError);
                OrderResult(order.LocalError);
                return;
            }
            _notice = "Waiting for host";
            _wire.Send(new MapMessage { Request = order });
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
