using System;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using SeaPower;
using Steamworks;
using UnityEngine;

namespace DynamicCampaignMod.Game.Session
{
    internal sealed partial class SharedCampaign
    {
        private const string InviteKey = "dcm_invite_v1", ListenKey = "dcm_battle_v1", ReturnKey = "dcm_return_v1";
        private BattleParty _party;
        private BattleLobbyApi _battleApi;
        private CallResult<LobbyCreated_t> _creating;
        private LobbySetup _setup;
        private LobbyDeparture _departure;
        private long _departurePoll, _departureFault;
        private CampaignInvite _requested => _setup?.Pending == true ? _setup.Invite : null;
        private ulong _ignored;
        private bool _manualBattle;
        private CampaignSession.GuestExit _guestExit;
        private GuestMission _mission;

        // Observe the short reception interval independently of the 250 ms
        // lobby poll. Only the original scene and manager can own an exit.
        private void ObserveTransfer()
        {
            if (_mission == null || _manualBattle || _mission.Released || _mission.Changed) return;
            try
            {
                var api = Battles;
                if (!_mission.Verified && api.Current && api.Lobby == _party?.Lobby && api.Running)
                    _mission.ObserveTransfer(api.Receiving, api.TransferState);
                if (BattleScene && Singleton<MissionManager>.InstanceExists() && CampaignSession.GuestMissionReady)
                    _mission.Observe(UnityEngine.SceneManagement.SceneManager.GetSceneByBuildIndex(2).handle,
                        Singleton<MissionManager>.Instance);
            }
            catch (Exception) { /* Leave uncertain ownership unconfirmed. */ }
        }
        private bool _retryUnload;
        private const string LoadedKey = "dcm_loaded_v1";
        private const string MapReadyKey = "dcm_map_ready_v4";
        private const string InstallKey = "dcm_install_v1";
        private string _install, _otherInstall;

        // Share only the installation category, never a path or local mod list.
        private void CheckInstall(BattleParty party, CSteamID room)
        {
            if (_install == null)
            {
                string folder = GameFiles.ModFolder()?.Replace('\\', '/');
                if (string.IsNullOrEmpty(folder)) return;
                _install = folder.IndexOf("/workshop/content/", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "Workshop" : "Local";
                SteamMatchmaking.SetLobbyMemberData(room, InstallKey, _install);
            }
            if (_otherInstall != null) return;
            var peer = new CSteamID(party.Hosting ? party.Invite.Guest : party.Invite.Host);
            string value = SteamMatchmaking.GetLobbyMemberData(room, peer, InstallKey);
            if (value == "Local" || value == "Workshop") _otherInstall = value;
        }

        private string AnnounceMapReady()
        {
            if (_pairing.Suspended || _manualBattle || _guest?.InputReady != true || _guest.Frame.Joining || _party?.Parked != true ||
                _party.Hosting || _guest.Frame.Phase == "Battle" || !CampaignSession.GuestDisplay ||
                !CampaignSession.Active || CampaignSession.Loading || Tactical || _leaving || _loading)
            {
                WithdrawMapReady();
                return null;
            }
            try
            {
                var prompt = CampaignSession.Sim?.Prompts;
                var key = prompt?.ReadyKey(_guest.Frame, _guest.PresentedSync);
                // Eligibility can change without changing the deployment itself.
                if (key == null || _open || CampaignSession.UI?.DeploymentVisible(prompt) != true || !Paired(_party) ||
                    !Battles.Configured(false) || Battles.Busy || Battles.Recovering)
                {
                    WithdrawMapReady();
                    return null;
                }
                long now = _clock();
                if (_announcedMap != key || _announcedParty != _party || _announcedSession != _guest.Frame.Session ||
                    _withdrawAttempts != 0 || _clearedMap)
                {
                    ForgetMapReady();
                    _announcedMap = key;
                    _announcedParty = _party;
                    _announcedSession = _guest.Frame.Session;
                    _announcedSync = _guest.PresentedSync;
                }
                if (now < _checkAnnouncement) return key;
                var room = new CSteamID(_party.Lobby);
                _checkAnnouncement = now + 250;
                if (SteamMatchmaking.GetLobbyMemberData(room, SteamUser.GetSteamID(), MapReadyKey) == key)
                {
                    _announceAttempts = 0;
                    return key;
                }
                if (_announceAttempts >= ReadinessLimit)
                {
                    _notice = "Steam has not confirmed battle readiness. Reconnect the campaign.";
                    return null;
                }
                _checkAnnouncement = now + (250L << _announceAttempts++);
                try
                {
                    SteamMatchmaking.SetLobbyMemberData(room, MapReadyKey, key);
                    if (SteamMatchmaking.GetLobbyMemberData(room, SteamUser.GetSteamID(), MapReadyKey) == key)
                    {
                        _announceAttempts = 0;
                        _checkAnnouncement = now + 250;
                    }
                }
                catch (Exception) { _notice = "Waiting for Steam to confirm guest readiness."; }
                return key;
            }
            catch (Exception)
            {
                WithdrawMapReady();
                _notice = "Waiting for Steam to confirm guest readiness.";
                return null;
            }
        }
        private string _announcedMap, _announcedSession;
        private BattleParty _announcedParty;
        private int _withdrawAttempts, _announceAttempts;
        private long _retryWithdrawal, _checkAnnouncement, _announcedSync;
        private bool _clearedMap;
        private const int ReadinessLimit = 5;
        private readonly BattleParty.Receipt _loadedReceipt = new BattleParty.Receipt();
        private readonly BattleParty.Receipt _returnReceipt = new BattleParty.Receipt();

        private void Acknowledge(BattleParty.Receipt receipt, CSteamID room, string key, string token)
        {
            long now = _clock();
            if (!receipt.Due(token, now)) return;
            try
            {
                SteamMatchmaking.SetLobbyMemberData(room, key, token);
                if (SteamMatchmaking.GetLobbyMemberData(room, SteamUser.GetSteamID(), key) == token)
                    receipt.Observed(now);
            }
            catch (Exception) { _notice = "Waiting for Steam to deliver the battle acknowledgement."; }
        }
        private string _stall, _progress;
        private long _retryMapAt;

        internal static string BattleRefusal(CampaignSim sim, int encounter)
        {
            var link = _instance;
            if (link == null || link._session != sim && link._world != sim) return null;
            if (!Hosting || link._world != sim || link._wire?.Connected != true || link._wire.Error != null)
                return "Connect the guest in Ctrl+F6 before starting a battle.";
            if (sim.State.PendingEngagement?.Id != encounter) return "This encounter has changed. Reopen deployment.";
            if (link._manualBattle || link._party == null) return "Reconnect the campaign in Ctrl+F6 before starting another battle.";
            if (link._lastBattle != 0 || !link._party.Parked || Battle.BattleSession.SharedBattle)
                return "Waiting for the previous tactical session to close.";
            if (link._pairing.Suspended) return "Wait while Steam verifies the campaign lobby.";
            if (link._host.Joining) return "Waiting for the guest map to finish loading.";
            if (link._waitReady) return "Waiting for the guest to select Ready to resume in Ctrl+F6.";
            if (Battle.BattleSession.NeedsRecovery(sim)) return "Recover the campaign from the last verified save first.";
            if (Battle.BattleSession.NeedsVerifiedSave(sim)) return "Retry the post-battle save first.";
            if (CampaignSession.Loading) return "Wait for the campaign map to finish loading.";
            try
            {
                var api = link.Battles;
                var party = link._party;
                if (!link.Paired(party)) return "The two campaign seats are no longer paired. Check the Steam lobby.";
                if (!api.Configured(true)) return "Set Seapower Multiplayer to Steam transport with PvP off.";
                if (api.Recovering) return "Wait for Seapower Multiplayer to finish reconnecting.";
                if (api.Busy) return "Wait for the tactical transfer or scene load to finish.";
                if (api.Running || api.Live) return "The tactical session is still active. Check Ctrl+F9.";
                var prompt = sim.ReadPrompts?.Invoke();
                var expected = prompt?.ReadyKey(link._publisher.Latest, link._host.LastSync);
                if (expected == null || prompt.Encounter != encounter || !link._host.DeploymentPresented(expected) ||
                    SteamMatchmaking.GetLobbyMemberData(new CSteamID(party.Lobby), new CSteamID(party.Invite.Guest),
                        MapReadyKey) != expected)
                    return "Waiting for the guest deployment. Have the guest close menus and finish any deployment edits.";
                return null;
            }
            catch (Exception) { return "Unable to verify the tactical lobby. Check Ctrl+F9 and reconnect."; }
        }

        private long _checkLobby, _nextParty;
        private int _lastBattle;
        private BattleLobbyApi Battles
        {
            get
            {
                if (_battleApi != null && !_battleApi.Current && _setup == null && _party == null &&
                    _departure == null && _wire == null && !Tactical)
                    _battleApi = null;
                return _battleApi ??= new BattleLobbyApi(Loaded("SeapowerMultiplayer"));
            }
        }

        private void CreateParty(CampaignInvite invite)
        {
            if (_setup != null || _departure != null)
            {
                _notice = "Waiting for Steam to finish closing the previous lobby.";
                return;
            }
            if (_wire != null || Tactical || _session == null || CampaignSession.Loading || CampaignSession.Interrupted) return;
            var api = Battles;
            if (!api.Configured(true) || api.Running || api.Lobby != 0 || api.Busy || api.Recovering)
            {
                _notice = "Use Steam transport, turn PvP off and leave any other session first.";
                return;
            }
            if (!SteamUser.BLoggedOn() || !Friend(invite.Guest)) { _notice = "Check your Steam friends list."; return; }
            GameClock.StartPaused();
            var ticket = _setup = new LobbySetup(invite, _clock());
            _notice = "Creating a private Steam lobby...";
            try
            {
                // The plugin listens for all lobby creations. Use one private two-person lobby
                // shared with it, never a second lobby that would replace its current session.
                _creating = CallResult<LobbyCreated_t>.Create((result, failed) =>
                {
                    if (_setup == ticket)
                        ticket.Created(!failed && result.m_eResult == EResult.k_EResultOK ? result.m_ulSteamIDLobby : 0, _clock());
                });
                var call = SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypePrivate, 2);
                if (call == SteamAPICall_t.Invalid) throw new InvalidOperationException();
                _creating.Set(call);
            }
            catch
            {
                ForgetCreation();
                _notice = "Steam could not create a private lobby.";
            }
        }

        private void ForgetCreation()
        {
            _setup = null;
            _creating?.Dispose();
            _creating = null;
        }

        private void CancelCreation() => _setup?.Cancel(_clock());

        // Never tear down a live mission to clean up a campaign session.
        // The callback, Steam roster and plug-in can settle in either order.
        private void RetireLobby()
        {
            if (_setup == null && _departure == null) return;
            long now = _clock();
            if (_setup is LobbySetup setup)
            {
                bool pending = setup.Pending;
                if (!CampaignSession.Active || CampaignSession.Loading || CampaignSession.Interrupted ||
                    _session == null || _session != CampaignSession.Sim) setup.Cancel(now);
                if (setup.Check(now)) return;
                if (pending) _notice = "Lobby setup expired. Waiting for Steam to close it.";
                if (setup.Failed || setup.Expired(now))
                {
                    if (setup.Failed) _notice = "Steam could not create a private lobby. Please try again.";
                    else _notice = "Lobby creation could not be confirmed. Check Ctrl+F9 before retrying.";
                    ForgetCreation();
                }
                else if (setup.Room != 0)
                {
                    _departure = new LobbyDeparture(new BattleParty(setup.Room, setup.Invite, true), empty: true);
                    ForgetCreation();
                }
            }
            var departing = _departure;
            if (departing == null || _wire != null || _party != null || now < _departurePoll) return;
            _departurePoll = now + 500;
            if (Tactical || CampaignSession.Loading || _loading || _leaving)
            {
                departing.Defer();
                _departureFault = 0;
                return;
            }
            try
            {
                var api = Battles;
                var room = new CSteamID(departing.Room);
                ulong current = api.Lobby;
                bool same = current == departing.Room;
                int count = same ? SteamMatchmaking.GetNumLobbyMembers(room) : 0;
                var step = departing.Poll(now, api.Current, !api.Live && !api.Busy && !api.Recovering,
                    api.Running, current, api.Owner, same ? SteamMatchmaking.GetLobbyOwner(room).m_SteamID : 0,
                    SteamUser.GetSteamID().m_SteamID, same ? SteamMatchmaking.GetLobbyMemberLimit(room) : 0, count,
                    count > 0 ? SteamMatchmaking.GetLobbyMemberByIndex(room, 0).m_SteamID : 0,
                    count > 1 ? SteamMatchmaking.GetLobbyMemberByIndex(room, 1).m_SteamID : 0,
                    same ? SteamMatchmaking.GetLobbyData(room, InviteKey) : null);
                switch (step)
                {
                    case LobbyDeparture.Action.Park: api.Park(departing.Hosting); break;
                    case LobbyDeparture.Action.Leave: api.Leave(); break;
                    case LobbyDeparture.Action.Done: _departure = null; break;
                    case LobbyDeparture.Action.Manual:
                        _departure = null;
                        _notice = "Unable to verify the previous lobby. Check Ctrl+F9 before starting another session.";
                        break;
                }
                _departureFault = 0;
            }
            catch (Exception)
            {
                if (_departureFault == 0) _departureFault = now + 30000;
                if (now < _departureFault) return;
                _departure = null;
                _notice = "Check Ctrl+F9 and leave the previous lobby manually.";
            }
        }

        private void CheckLobby()
        {
            if (Tactical || _wire != null || _leaving || _loading || _departure != null) return;
            try
            {
                if (_requested != null && _setup.Room != 0)
                {
                    // The plug-in can observe creation after the Steam result.
                    ulong id = _setup.Room;
                    var invite = _requested;
                    if (Battles.Lobby != id || Battles.Owner != invite.Host || !_setup.Check(_clock())) return;
                    var lobby = new CSteamID(id);
                    if (SteamUser.GetSteamID().m_SteamID != invite.Host ||
                        SteamMatchmaking.GetLobbyOwner(lobby).m_SteamID != invite.Host ||
                        SteamMatchmaking.GetNumLobbyMembers(lobby) != 1 || SteamMatchmaking.GetLobbyMemberLimit(lobby) != 2 ||
                        SteamMatchmaking.GetLobbyMemberByIndex(lobby, 0).m_SteamID != invite.Host || !Battles.Configured(true) ||
                        !string.IsNullOrEmpty(SteamMatchmaking.GetLobbyData(lobby, InviteKey)) ||
                        !SteamMatchmaking.SetLobbyData(lobby, InviteKey, invite.Encode()))
                        throw new InvalidOperationException();
                    ForgetCreation();
                    _party = new BattleParty(id, invite, true);
                    Connect(true, steam: invite);
                    return;
                }
                // Let the tactical plugin process the normal Steam invite, including a cold launch.
                // An invitation notification alone never starts a campaign.
                if (_creating != null || _pending != null || !CanJoinCampaign ||
                    _clock() < _checkLobby) return;
                _checkLobby = _clock() + 1000;
                if (!SteamUser.BLoggedOn() || Loaded("SeapowerMultiplayer") == null) return;
                ulong current = Battles.Lobby;
                if (current == 0 || current == _ignored) return;
                var room = new CSteamID(current);
                string data = SteamMatchmaking.GetLobbyData(room, InviteKey);
                if (!string.IsNullOrEmpty(data) && Offer(current, data, SteamMatchmaking.GetLobbyOwner(room).m_SteamID))
                    _ignored = current;
            }
            catch (Exception)
            {
                if (_requested == null && _party == null) return;
                CancelCreation();
                Close("Lobby pairing failed. Check the multiplayer mod in Ctrl + F9.");
            }
        }

        private readonly LobbyRecovery _pairing = new LobbyRecovery();

        private bool Paired(BattleParty party) => Membership(party) == LobbyRecovery.Membership.Verified;

        private LobbyRecovery.Membership Membership(BattleParty party)
        {
            var lobby = new CSteamID(party.Lobby);
            var invite = party.Invite;
            ulong current = Battles.Lobby, owner = Battles.Owner, local = SteamUser.GetSteamID().m_SteamID;
            ulong actualOwner = SteamMatchmaking.GetLobbyOwner(lobby).m_SteamID;
            if (current != 0 && current != party.Lobby || owner != 0 && owner != invite.Host ||
                actualOwner != 0 && actualOwner != invite.Host ||
                local != 0 && local != (party.Hosting ? invite.Host : invite.Guest))
                return LobbyRecovery.Membership.Replaced;
            int count = SteamMatchmaking.GetNumLobbyMembers(lobby);
            if (count > 2) return LobbyRecovery.Membership.Replaced;
            ulong first = count > 0 ? SteamMatchmaking.GetLobbyMemberByIndex(lobby, 0).m_SteamID : 0;
            ulong second = count > 1 ? SteamMatchmaking.GetLobbyMemberByIndex(lobby, 1).m_SteamID : 0;
            bool Other(ulong id) => id != 0 && id != invite.Host && id != invite.Guest;
            if (Other(first) || Other(second)) return LobbyRecovery.Membership.Replaced;
            string key = SteamMatchmaking.GetLobbyData(lobby, InviteKey);
            if (string.IsNullOrEmpty(key)) return LobbyRecovery.Membership.Unavailable;
            if (key != invite.Encode()) return LobbyRecovery.Membership.Replaced;
            return count == 2 && owner == invite.Host &&
                party.Matches(current, actualOwner, local, first, second, SteamMatchmaking.GetLobbyMemberLimit(lobby))
                ? LobbyRecovery.Membership.Verified : LobbyRecovery.Membership.Unavailable;
        }

        // Run before consuming orders or capturing new state. A momentarily empty
        // Steam roster must neither authorize a command nor disable the bridge.
        private bool VerifyPairing(bool commands)
        {
            long now = _clock();
            if (!_pairing.Due(now, commands)) return !_pairing.Suspended;
            LobbyRecovery.Membership observed;
            try { observed = _party == null ? LobbyRecovery.Membership.Replaced : Membership(_party); }
            catch (Exception) { observed = LobbyRecovery.Membership.Unavailable; }
            switch (_pairing.Observe(observed, now))
            {
                case LobbyRecovery.Result.Disconnect:
                    Close("Lobby membership changed. Reconnect the campaign.");
                    return false;
                case LobbyRecovery.Result.Suspend:
                    WithdrawMapReady();
                    CancelInput();
                    if (Hosting && CampaignSession.Active && !Tactical) GameClock.StartPaused();
                    if (_guest != null) RefreshMap(_wire, rejoin: true);
                    _notice = "Checking the original Steam lobby. Campaign orders are paused.";
                    return false;
                case LobbyRecovery.Result.Wait:
                    return false;
                case LobbyRecovery.Result.Repair:
                    if (_host != null)
                    {
                        _host.ResumePair(_publisher, _host.LastSync);
                        _publications.Force();
                    }
                    _notice = "Lobby restored. Waiting for the guest to display a fresh map.";
                    break;
            }
            return true;
        }

        private void AcceptParty(CampaignInvite invite)
        {
            var party = _pending?.Party;
            if (party == null || party.Invite != invite || !CanJoinCampaign || !_pending.MayOpen(party, _clock(), SafeEntry) || !Battles.Configured(false) ||
                Battles.Live || Battles.Busy || Battles.Recovering || !Paired(party))
                throw new InvalidOperationException("Check lobby membership and the multiplayer mod's Steam transport setting.");
            _party = party;
        }

        private void DeclineParty()
        {
            // Steam already joined the room when the player accepted the overlay invite.
            // Declining the campaign must not abandon a different session opened since.
            try
            {
                if (_pending != null && !Tactical && !Battles.Live && !Battles.Busy && !Battles.Recovering &&
                    Paired(_pending.Party)) Battles.Leave();
            }
            catch (Exception) { /* Leave a changed or unknown lobby under manual control. */ }
            _pending = null;
            _joining = null;
            _open = _abandonedDisplay && CampaignSession.GuestBlank;
        }

        private void ReleaseParty()
        {
            CancelCreation();
            _pairing.Reset();
            _nextParty = 0;
            _lastBattle = 0;
            _manualBattle = false;
            _mission = null;
            _guestExit?.CancelScheduled();
            _guestExit = null;
            _retryUnload = false;
            _loadedReceipt.Reset();
            _returnReceipt.Reset();
            ForgetMapReady();
            _stall = _progress = null;
            _retryMapAt = 0;
            _install = _otherInstall = null;
            var party = _party;
            _party = null;
            if (party == null) return;
            _departure = new LobbyDeparture(party);
            _departureFault = _departurePoll = 0;
            RetireLobby();
        }

        private void ForgetMapReady()
        {
            _announcedMap = _announcedSession = null;
            _announcedParty = null;
            _announceAttempts = _withdrawAttempts = 0;
            _checkAnnouncement = _retryWithdrawal = 0;
            _clearedMap = false;
        }

        private void WithdrawMapReady()
        {
            if (_announcedMap == null) return;
            var party = _announcedParty;
            if (party == null || party != _party || party.Hosting || _guest?.Frame?.Session != _announcedSession)
            {
                ForgetMapReady();
                return;
            }
            long now = _clock();
            if (now < _retryWithdrawal || _withdrawAttempts >= ReadinessLimit) return;
            _retryWithdrawal = now + (250L << _withdrawAttempts++);
            try
            {
                var room = new CSteamID(party.Lobby);
                var seat = SteamUser.GetSteamID();
                // Do not touch a replacement lobby, even if a delayed retry fires.
                if (Battles.Lobby == party.Lobby && seat.m_SteamID == party.Invite.Guest &&
                    SteamMatchmaking.GetLobbyData(room, InviteKey) == party.Invite.Encode())
                {
                    // A delayed earlier write can become visible after the clear.
                    // Keep watching this seat until the next deployment or session.
                    if (!_clearedMap || !string.IsNullOrEmpty(SteamMatchmaking.GetLobbyMemberData(room, seat, MapReadyKey)))
                        SteamMatchmaking.SetLobbyMemberData(room, MapReadyKey, "");
                    if (string.IsNullOrEmpty(SteamMatchmaking.GetLobbyMemberData(room, seat, MapReadyKey)))
                    {
                        _clearedMap = true;
                        _withdrawAttempts = 0;
                        _retryWithdrawal = now + 250;
                        return;
                    }
                }
            }
            catch (Exception) { /* Keep the original advertisement for a timed retry. */ }
            if (_withdrawAttempts == ReadinessLimit)
                _notice = "Steam could not clear battle readiness. Reconnect before starting a battle.";
        }

        private bool CanRetryUnload => _guestExit?.CanRetry == true && !_pairing.Suspended &&
            !_loading && !_leaving && !Battle.BattleSession.Active && _wire?.Connected == true &&
            _guest != null && !_guest.Frozen && !_guest.Backlogged && _party?.CanRetryUnload(_guest.Frame) == true;

        private bool FinishParking(BattleParty party, BattleLobbyApi api)
        {
            if (!party.ConfirmPark(!api.Running && !api.Busy && !api.Recovering && !api.Live))
            {
                _progress = "Waiting for the tactical connection to close";
                if (party.Stalled(_progress, _clock() / 1000d)) _stall = _progress;
                return false;
            }
            _guestExit = null;
            _mission = null;
            _retryUnload = false;
            if (party.Hosting)
            {
                _host.Returned(_lastBattle);
                _publications.Force();
                _lastBattle = 0;
            }
            return true;
        }

        private void TickParty(MapFrame frame)
        {
            if (_party == null || _manualBattle || frame == null || _wire == null || !_wire.Connected ||
                _clock() < _nextParty) return;
            _nextParty = CampaignTiming.Advance(_clock(), _nextParty, 250);
            try
            {
                var party = _party;
                var api = Battles;
                if (!api.Configured(party.Hosting)) throw new InvalidOperationException();
                bool battle = frame.Phase == "Battle";
                var room = new CSteamID(party.Lobby);
                party.Bind(frame.BattlePhase, frame.Encounter, frame.Attempt);
                bool ready = !api.Busy && !api.Recovering;
                if (party.Parking && !FinishParking(party, api)) return;
                if (_mission != null && !_mission.Current(party, frame))
                    throw new InvalidOperationException("The tactical scene changed.");
                bool clear = !Tactical && !_loading && !_leaving && !CampaignSession.Loading &&
                    _guestExit?.Retrying != true && ready && !api.Live;
                if (!battle && _mission != null)
                    clear &= _mission.CanReturn(party, frame, !api.Busy && !api.Recovering);
                bool available = battle
                    ? party.Hosting ? Battle.BattleSession.Active && Battle.BattleSession.SharedBattle && api.Live &&
                        (api.Running ? !api.Recovering : ready)
                        : clear && !CampaignSession.Active
                    : clear;
                if (!battle && party.Hosting && _lastBattle != 0)
                {
                    // Wait for the other player to exit before parking the host transport.
                    available &= SteamMatchmaking.GetLobbyMemberData(room, new CSteamID(party.Invite.Guest),
                        ReturnKey) == party.Listener(_lastBattle);
                }
                string listener = battle && !party.Hosting ? SteamMatchmaking.GetLobbyData(room, ListenKey) : null;
                if (!battle && clear && _otherInstall == null)
                    try { CheckInstall(party, room); }
                    catch (Exception) { /* A missing installation hint must not close the lobby. */ }
                if (battle && party.Hosting && party.Mission != BattleParty.Transfer.Loaded)
                {
                    party.ConfirmLoaded(SteamMatchmaking.GetLobbyMemberData(room, new CSteamID(party.Invite.Guest), LoadedKey));
                    if (party.Mission == BattleParty.Transfer.Loaded) _publications.Force();
                }
                if (!battle || frame.MissionLoaded) _loadedReceipt.Reset();
                else if (!party.Hosting && ready && api.Established && BattleScene && CampaignSession.GuestMissionReady &&
                    listener == party.Listener(frame.PhaseId) && Singleton<MissionManager>.InstanceExists() &&
                    _mission?.Loaded(party, frame, UnityEngine.SceneManagement.SceneManager.GetSceneByBuildIndex(2).handle,
                        Singleton<MissionManager>.Instance) == true)
                    Acknowledge(_loadedReceipt, room, LoadedKey, listener);
                switch (party.Advance(frame.PhaseId, battle, available, listener, api.Established, api.Busy, api.TransferStarted))
                {
                    case BattleParty.Step.Park:
                        party.BeginPark();
                        api.Park(party.Hosting);
                        if (!FinishParking(party, api)) return;
                        break;
                    case BattleParty.Step.Listen:
                        _lastBattle = frame.PhaseId;
                        if (!GameTime.IsPaused()) GameTime.Pause();
                        api.Start(true);
                        if (!SteamMatchmaking.SetLobbyData(room, ListenKey, party.Listener(frame.PhaseId)))
                            throw new InvalidOperationException();
                        break;
                    case BattleParty.Step.Join:
                        if (BattleScene || _mission != null || !Paired(party) ||
                            !string.IsNullOrEmpty(listener) && listener != party.Listener(frame.PhaseId))
                            throw new InvalidOperationException();
                        _mission = new GuestMission(party, frame, api.TransferState);
                        api.Start(false);
                        ObserveTransfer();
                        break;
                    case BattleParty.Step.SendMission:
                        api.Send(party.Invite.Guest);
                        break;
                    case BattleParty.Step.Manual:
                        throw new InvalidOperationException();
                }
                if (!battle && party.Returning && _guestExit == null && BattleScene &&
                    !Battle.BattleSession.Active && ready && _mission != null && Paired(party))
                {
                    _guestExit = CampaignSession.ReserveGuestExit(_mission, party, frame);
                    _guestExit?.Begin();
                }
                _guestExit?.CheckStart();
                if (_retryUnload)
                {
                    _retryUnload = false;
                    if (ready && CanRetryUnload && Paired(party))
                        _guestExit.Retry();
                }
                string waiting = api.Recovering ? "Steam recovery" :
                    battle ? party.Hosting ? party.Mission == BattleParty.Transfer.Loaded ? null : "Guest transfer " + party.Mission
                        : frame.MissionLoaded ? null : BattleScene ? "Mission loading" : "Battle connection"
                    : _guestExit != null ? "Mission unloading" :
                      party.Returning && BattleScene && _mission?.Verified != true ? "Unable to verify the mission. Exit it manually, then reconnect if needed" :
                      party.Returning && _mission?.AwaitingScene == true
                        ? "Waiting for the earlier mission load" : party.Returning || _lastBattle != 0 && party.Hosting ? "Campaign return"
                    : party.Hosting ? null : _loading || CampaignSession.Loading ? "Campaign scene loading"
                    : CampaignSession.Active ? null
                    : api.Busy ? "Waiting for Seapower Multiplayer" : "Preparing the campaign map";
                // Live map traffic does not imply that the scene loader is making progress.
                _progress = waiting;
                _stall = _guestExit?.Failed == true && !_guestExit.Retrying ? "Mission unload failed" :
                    !battle && party.Returning && BattleScene && ready && _mission?.Verified != true ? waiting :
                    party.Stalled(waiting, _clock() / 1000d) ? waiting + " is taking longer than usual" : null;
                if (battle || frame.BattlePhase == 0) _returnReceipt.Reset();
                else if (!party.Hosting && clear)
                {
                    int returned = party.ReturnedPhase(SteamMatchmaking.GetLobbyData(room, ListenKey));
                    if (returned == frame.BattlePhase)
                        Acknowledge(_returnReceipt, room, ReturnKey, party.Listener(returned));
                }
                if (_returnReceipt.Exhausted || _loadedReceipt.Exhausted)
                    _stall = "Still waiting for the host to confirm the battle transition";
            }
            catch (Exception)
            {
                WithdrawMapReady();
                _party.Disable();
                _stall = _progress = null;
                _manualBattle = true;
                _notice = _mission?.Changed == true ? "The tactical scene changed. Leave it manually and reconnect the campaign." :
                    "The tactical connection could not be verified. Check Ctrl+F9 and reconnect the campaign.";
                _open = true;
            }
        }
    }
}
