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
        private CampaignInvite _requested;
        private ulong _created, _offered, _ignored;
        private bool _manualBattle;
        private CampaignSession.GuestExit _guestExit;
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
                if (key == null || CampaignSession.UI?.DeploymentVisible(prompt) != true || !Paired(_party) ||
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
                    return "Waiting for the guest to display the current deployment. Check Ctrl+F6.";
                return null;
            }
            catch (Exception) { return "Unable to verify the tactical lobby. Check Ctrl+F9 and reconnect."; }
        }

        private long _checkLobby, _createUntil, _nextParty, _creation;
        private int _lastBattle;
        private BattleLobbyApi Battles => _battleApi ??= new BattleLobbyApi(Loaded("SeapowerMultiplayer"));

        private void CreateParty(CampaignInvite invite)
        {
            if (_creating != null || _created != 0 || _requested != null || _wire != null || Tactical || _session == null) return;
            var api = Battles;
            if (!api.Configured(true) || api.Running || api.Lobby != 0 || api.Busy || api.Recovering)
            {
                _notice = "Use Steam transport, turn PvP off and leave any other session first.";
                return;
            }
            if (!SteamUser.BLoggedOn() || !Friend(invite.Guest)) { _notice = "Check your Steam friends list."; return; }
            GameClock.StartPaused();
            _requested = invite;
            _createUntil = _clock() + 20000;
            _notice = "Creating a private Steam lobby...";
            try
            {
                // The plugin listens for all lobby creations. Use one private two-person lobby
                // shared with it, never a second lobby that would replace its current session.
                long generation = ++_creation;
                _creating = CallResult<LobbyCreated_t>.Create((result, failed) =>
                {
                    if (generation == _creation && _requested == invite && _clock() < _createUntil) Created(result, failed);
                });
                var call = SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypePrivate, 2);
                if (call == SteamAPICall_t.Invalid) throw new InvalidOperationException();
                _creating.Set(call);
            }
            catch
            {
                _creating?.Dispose();
                _creating = null;
                _requested = null;
                _notice = "Steam could not create a private lobby.";
            }
        }

        private void Created(LobbyCreated_t result, bool failed)
        {
            _creating?.Dispose();
            _creating = null;
            if (failed || result.m_eResult != EResult.k_EResultOK || result.m_ulSteamIDLobby == 0)
            {
                _requested = null;
                _notice = "Private lobby unavailable. Check Steam and try again.";
                return;
            }
            _created = result.m_ulSteamIDLobby;
        }

        private void CancelCreation()
        {
            _creation++;
            _creating?.Dispose();
            _creating = null;
            _requested = null;
        }

        private void CheckLobby()
        {
            if (Tactical || _wire != null || _leaving || _loading) return;
            try
            {
                if (_requested != null && (_clock() >= _createUntil ||
                    !CampaignSession.Active || _session == null || _session != CampaignSession.Sim))
                {
                    CancelCreation();
                    _notice = "Lobby setup timed out. Check Ctrl + F9 before retrying.";
                }
                if (_created != 0)
                {
                    // The plugin can receive its callback after the call result.
                    if (Battles.Lobby != _created || Battles.Owner != SteamUser.GetSteamID().m_SteamID)
                    {
                        if (_requested == null) _created = 0;
                        return;
                    }
                    ulong id = _created;
                    _created = 0;
                    if (_requested == null) { Battles.Leave(); return; }
                    var invite = _requested;
                    _requested = null;
                    _party = new BattleParty(id, invite, true);
                    var lobby = new CSteamID(id);
                    if (SteamMatchmaking.GetLobbyOwner(lobby).m_SteamID != invite.Host ||
                        SteamMatchmaking.GetNumLobbyMembers(lobby) != 1 || SteamMatchmaking.GetLobbyMemberLimit(lobby) != 2 ||
                        !Battles.Configured(true) || !SteamMatchmaking.SetLobbyData(lobby, InviteKey, invite.Encode()))
                        throw new InvalidOperationException();
                    Connect(true, steam: invite);
                    return;
                }
                // Let the tactical plugin process the normal Steam invite, including a cold launch.
                // Only offer a campaign after validating the local user, owner and intended seat.
                if (_creating != null || _pending != null || _session != null || CampaignSession.Sim != null ||
                    _clock() < _checkLobby) return;
                _checkLobby = _clock() + 1000;
                if (!SteamUser.BLoggedOn() || Loaded("SeapowerMultiplayer") == null) return;
                ulong current = Battles.Lobby;
                if (current == 0 || current == _ignored) return;
                var room = new CSteamID(current);
                string data = SteamMatchmaking.GetLobbyData(room, InviteKey);
                if (string.IsNullOrEmpty(data) || !Offer(data, SteamMatchmaking.GetLobbyOwner(room).m_SteamID)) return;
                _offered = _ignored = current;
                _notice = "Steam lobby   /   Automatic cooperative battle connections";
            }
            catch (Exception)
            {
                if (_requested == null && _party == null) return;
                _requested = null;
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
            var party = new BattleParty(_offered, invite, false);
            if (!Battles.Configured(false) || !Paired(party))
                throw new InvalidOperationException("Check lobby membership and the multiplayer mod's Steam transport setting.");
            _party = party;
            _offered = 0;
        }

        private void DeclineParty()
        {
            // Steam already joined the room when the player accepted the overlay invite.
            // Declining the campaign must not abandon a different session opened since.
            try
            {
                if (_offered != 0 && _pending != null && !Tactical && !Battles.Live && !Battles.Busy &&
                    Paired(new BattleParty(_offered, _pending, false))) Battles.Leave();
            }
            catch (Exception) { /* Leave a changed or unknown lobby under manual control. */ }
            _offered = 0;
            _pending = null;
            _joining = null;
            _open = false;
        }

        private void ReleaseParty()
        {
            CancelCreation();
            _pairing.Reset();
            _nextParty = 0;
            _lastBattle = 0;
            _manualBattle = false;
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
            if (party == null || Tactical) return;
            try
            {
                // Never disconnect an unrelated lobby or interrupt a tactical mission.
                if (Battles.Lobby == party.Lobby && !Battles.Live && !Battles.Busy &&
                    (SteamMatchmaking.GetNumLobbyMembers(new CSteamID(party.Lobby)) == 1 || Paired(party)) &&
                    SteamUser.GetSteamID().m_SteamID == (party.Hosting ? party.Invite.Host : party.Invite.Guest))
                    Battles.Leave();
            }
            catch (Exception) { /* A missing plugin leaves manual lobby controls in charge. */ }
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
                bool clear = !Tactical && !_loading && !_leaving && !CampaignSession.Loading &&
                    _guestExit?.Retrying != true && ready;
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
                    listener == party.Listener(frame.PhaseId))
                    Acknowledge(_loadedReceipt, room, LoadedKey, listener);
                switch (party.Advance(frame.PhaseId, battle, available, listener, api.Established, api.Busy, api.TransferStarted))
                {
                    case BattleParty.Step.Park:
                        api.Park(party.Hosting);
                        _guestExit = null;
                        _retryUnload = false;
                        if (party.Hosting)
                        {
                            _host.Returned(_lastBattle);
                            _publications.Force();
                            _lastBattle = 0;
                        }
                        break;
                    case BattleParty.Step.Listen:
                        _lastBattle = frame.PhaseId;
                        if (!GameTime.IsPaused()) GameTime.Pause();
                        api.Start(true);
                        if (!SteamMatchmaking.SetLobbyData(room, ListenKey, party.Listener(frame.PhaseId)))
                            throw new InvalidOperationException();
                        break;
                    case BattleParty.Step.Join:
                        api.Start(false);
                        break;
                    case BattleParty.Step.SendMission:
                        api.Send(party.Invite.Guest);
                        break;
                    case BattleParty.Step.Manual:
                        throw new InvalidOperationException();
                }
                if (!battle && party.Returning && _guestExit == null && BattleScene &&
                    !Battle.BattleSession.Active && ready)
                    _guestExit = CampaignSession.TryUnloadGuestBattle();
                if (_retryUnload)
                {
                    _retryUnload = false;
                    if (ready && CanRetryUnload && Paired(party))
                        _guestExit.Retry();
                }
                string waiting = api.Recovering ? "Steam recovery" :
                    battle ? party.Hosting ? party.Mission == BattleParty.Transfer.Loaded ? null : "Guest transfer " + party.Mission
                        : frame.MissionLoaded ? null : BattleScene ? "Mission loading" : "Battle connection"
                    : _guestExit != null ? "Mission unloading" : party.Returning || _lastBattle != 0 && party.Hosting ? "Campaign return"
                    : party.Hosting ? null : _loading || CampaignSession.Loading ? "Campaign scene loading"
                    : CampaignSession.Active ? null
                    : api.Busy ? "Waiting for Seapower Multiplayer" : "Preparing the campaign map";
                // Live map traffic does not imply that the scene loader is making progress.
                _progress = waiting;
                _stall = _guestExit?.Failed == true && !_guestExit.Retrying ? "Mission unload failed" :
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
                _notice = "Steam lobby lost. Reconnect the campaign before the next battle.";
                _open = true;
            }
        }
    }
}
