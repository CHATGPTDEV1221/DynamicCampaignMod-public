using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;
using SeaPower;
using SeapowerUI.ViewModels;
using Steamworks;
using UnityEngine;

namespace DynamicCampaignMod.Game.Session
{
    internal sealed partial class SharedCampaign
    {
        private Callback<GameRichPresenceJoinRequested_t> _steamInvites;
        private Callback<SteamNetworkingMessagesSessionRequest_t> _steamRequests;
        private CampaignInvite _pending, _steamSession;
        private bool _useSteam, _checkedLaunch, _refreshFriends;
        private float _retrySteam, _expires;
        private readonly List<(ulong Id, string Name)> _friends = new List<(ulong, string)>();
        private Vector2 _friendScroll;
        private string _inviter;

        private static bool Friend(ulong id)
        {
            var user = new CSteamID(id);
            return user.IsValid() && user.BIndividualAccount() &&
                SteamFriends.GetFriendRelationship(user) == EFriendRelationship.k_EFriendRelationshipFriend;
        }

        private static string FriendName(ulong id)
        {
            string name = SteamFriends.GetFriendPersonaName(new CSteamID(id)) ?? "";
            name = new string(name.Where(c => !char.IsControl(c) && c != '<' && c != '>').Take(32).ToArray());
            return string.IsNullOrWhiteSpace(name) ? "Steam friend" : name;
        }

        // Sea Power initializes Steam and dispatches its callbacks. Lobby join requests and
        // presence from other mods must never start, replace or tear down a campaign.
        private void CheckSteamInvites()
        {
            CheckLobby();
            if (_refreshFriends)
            {
                _refreshFriends = false;
                if (_open && _wire == null && !Tactical && CampaignSession.Active) RefreshFriends();
            }
            if (_pending != null && Time.realtimeSinceStartup >= _expires)
            {
                _pending = null;
                _notice = "Invitation expired. Ask the host for a new one.";
            }
            if (_steamInvites != null && _checkedLaunch || Time.realtimeSinceStartup < _retrySteam ||
                _wire != null || Tactical || CampaignSession.Sim != null) return;
            _retrySteam = Time.realtimeSinceStartup + 5;
            try
            {
                if (!SteamUser.BLoggedOn()) return;
                _steamInvites ??= Callback<GameRichPresenceJoinRequested_t>.Create(
                    request => Offer(request.m_rgchConnect, request.m_steamIDFriend.m_SteamID));
                if (!Singleton<MenuSystemViewModel>.InstanceExists()) return;
                SteamApps.GetLaunchCommandLine(out string launch, 4096);
                _checkedLaunch = true;
                foreach (string arg in System.Environment.GetCommandLineArgs().Concat((launch ?? "").Split(' ')))
                    if (Offer(arg, null)) break;
            }
            catch (Exception) { /* Steam offline or still starting. LAN remains available. */ }
        }

        private bool Offer(string text, ulong? sender)
        {
            try
            {
                if (_wire != null || _exercise != null || _loading || _leaving || Tactical ||
                    CampaignSession.Sim != null || Plugin.Disabled != null || !SteamUser.BLoggedOn()) return false;
                var invite = CampaignInvite.Parse(text, SteamUser.GetSteamID().m_SteamID, sender);
                if (invite == null || !Friend(invite.Host)) return false;
                _inviter = FriendName(invite.Host);
                _offered = 0;
                _lobbyMode = false;
                _pending = invite;
                _expires = Time.realtimeSinceStartup + 300;
                _notice = "Steam campaign invitation";
                _open = _useSteam = true;
                CancelInput();
                return true;
            }
            catch (Exception) { return false; }
        }

        private MapConnection OpenSteam(CampaignInvite invite, bool host, string file, string terrain)
        {
            ulong other = host ? invite.Guest : invite.Host;
            if (!SteamUser.BLoggedOn() || SteamUser.GetSteamID().m_SteamID != (host ? invite.Host : invite.Guest)
                || !Friend(other)) throw new InvalidOperationException("Sign in to Steam and check your friends list.");
            SteamNetworkingUtils.InitRelayNetworkAccess();
            if (!host && _offered != 0) AcceptParty(invite);
            _steamSession = invite;
            if (host)
            {
                _steamRequests = Callback<SteamNetworkingMessagesSessionRequest_t>.Create(request =>
                {
                    // Session requests have no channel field. Only accept the selected peer
                    // during this invitation. Ignore every unrelated or late callback.
                    if (_steamSession != invite || _wire == null || _wire.Connected || _wire.Error != null || Tactical) return;
                    try
                    {
                        var identity = request.m_identityRemote;
                        if (identity.GetSteamID64() == other && Friend(other))
                            SteamNetworkingMessages.AcceptSessionWithUser(ref identity);
                    }
                    catch (Exception) { _notice = "Steam is unavailable. Disconnect and try again."; }
                });
            }
            var link = MapConnection.ViaPeer(new CampaignPeer(new SteamCampaignPeer(), invite, host),
                host, Version, () => MapCompatibility.Fingerprint(file, terrain));
            try
            {
                if (host && !(_party != null
                    ? SteamMatchmaking.InviteUserToLobby(new CSteamID(_party.Lobby), new CSteamID(other))
                    : SteamFriends.InviteUserToGame(new CSteamID(other), invite.Encode())))
                    throw new InvalidOperationException("Steam could not send the invitation. Try again.");
                return link;
            }
            catch { link.Dispose(); throw; }
        }

        private bool ConnectionOptions()
        {
            // Keep the same controls between Unity's layout and repaint passes.
            bool current = _useSteam;
            GUILayout.BeginHorizontal();
            if (Button("LAN"))
            {
                _useSteam = false;
                _notice = "LAN   /   Use a private network.";
            }
            bool direct = Button("Steam P2P");
            bool lobby = Button("Steam lobby");
            if (direct || lobby)
            {
                _lobbyMode = lobby;
                _useSteam = true;
                _refreshFriends = CampaignSession.Active;
                _notice = "Steam   /   Campaign co-op";
            }
            GUILayout.EndHorizontal();
            return current;
        }

        private void RefreshFriends()
        {
            _friends.Clear();
            try
            {
                if (!SteamUser.BLoggedOn()) throw new InvalidOperationException();
                const EFriendFlags flags = EFriendFlags.k_EFriendFlagImmediate;
                int count = SteamFriends.GetFriendCount(flags);
                for (int i = 0; i < count; i++)
                {
                    var user = SteamFriends.GetFriendByIndex(i, flags);
                    if (SteamFriends.GetFriendPersonaState(user) == EPersonaState.k_EPersonaStateOffline) continue;
                    _friends.Add((user.m_SteamID, FriendName(user.m_SteamID)));
                }
                _friends.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                _notice = _friends.Count > 0 ? "Invite one online Steam friend." : "No online friends. Refresh or use LAN.";
            }
            catch (Exception) { _notice = "Steam unavailable. Go online or choose LAN."; }
        }

        private void SteamPanel()
        {
            if (CampaignSession.Active)
            {
                if (_session == null || _session.State.Mode != CampaignMode.TheatreCommander)
                {
                    GUILayout.Label("Start a multiplayer campaign to invite a friend.");
                    return;
                }
                GUILayout.Label(_lobbyMode ? "One private lobby for campaign and battles. Both use Steam transport. Host turns PvP off."
                    : "Campaign only. Invite separately for each battle.");
                if (Button("Refresh Steam friends")) _refreshFriends = true;
                _friendScroll = GUILayout.BeginScrollView(_friendScroll, GUILayout.Height(Mathf.Min(160, Screen.height / 4)));
                foreach (var user in _friends)
                    if (Button($"Invite {user.Name}  ({user.Id})"))
                    {
                        try
                        {
                            var invite = CampaignInvite.Create(SteamUser.GetSteamID().m_SteamID, user.Id, _session.State.Definition.Id);
                            if (_lobbyMode) CreateParty(invite);
                            else Connect(true, steam: invite);
                        }
                        catch (Exception) { _notice = "Unable to invite this friend. Check Steam and try again."; }
                    }
                GUILayout.EndScrollView();
                return;
            }
            if (_pending == null)
            {
                GUILayout.Label(_lobbyMode ? "Use Steam transport and accept the host's private lobby invitation."
                    : "Accept the host's campaign invitation in Steam.");
                return;
            }
            GUILayout.Label($"From {_inviter}   /   {_pending.Campaign}");
            if (Button(_offered != 0 ? "Join campaign and share the battle lobby" : "Join Steam campaign")) JoinSteam();
            if (Button("Decline")) DeclineParty();
        }

        private void JoinSteam()
        {
            if (_pending == null || Tactical || CampaignSession.Sim != null) return;
            try
            {
                if (_joining?.Id != _pending.Campaign)
                {
                    // Match a local definition. Never build a file name from a Steam argument.
                    var files = Singleton<FileManager>.Instance;
                    _joining = null;
                    GameFiles.UseModFolderFallback();
                    foreach (string folder in files.GetDirectories(Patches.CampaignMenuPatch.CampaignsFolder))
                    {
                        string path = files.GetFiles(folder).FirstOrDefault(f => f.EndsWith("campaign.json"));
                        if (path == null) continue;
                        CampaignDefinition definition;
                        try { definition = CampaignDefinition.Load(path); }
                        catch (Exception) { continue; }
                        if (definition.Id == _pending.Campaign) { _joining = definition; break; }
                    }
                }
                if (_joining == null || _joining.comingSoon || _joining.lessons?.steps?.Count > 0)
                {
                    _notice = "Select the host's playable campaign in Multiplayer and choose Join.";
                    return;
                }
                Connect(false, steam: _pending);
            }
            catch (Exception) { _notice = "Open the matching campaign and choose Multiplayer, then Join."; }
        }
    }
}
