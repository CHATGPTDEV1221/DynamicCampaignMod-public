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
        private Callback<SteamNetworkingMessagesSessionRequest_t> _steamRequests;
        private CampaignJoin _pending, _entry;
        private bool _openedMap;
        private long _nextBlankCheck;
        private bool SafeEntry => CampaignJoin.SafeEntry(_openedMap, CampaignSession.MainMenu,
            CampaignSession.InCampaignScene, CampaignSession.Active || CampaignSession.Sim != null,
            Tactical, CampaignSession.Interrupted);
        private const string ReturnForInvite = "Return to the main menu to join the invited campaign. Your current screen will stay open.";
        private CampaignInvite _steamSession;
        private bool _refreshFriends;
        private readonly List<(ulong Id, string Name)> _friends = new List<(ulong, string)>();
        private Vector2 _friendScroll;
        private bool CanJoinCampaign => _wire == null && _session == null && _setup == null && _departure == null &&
            _party == null && !_loading && !_leaving && !Tactical && !CampaignSession.Loading && !CampaignSession.Interrupted &&
            !CampaignSession.Active && CampaignSession.Sim == null && Plugin.Disabled == null;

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
            if (_pending == null) return;
            if (!CanJoinCampaign)
            {
                // A new game or a tactical scene took over. Leave its lobby alone.
                _pending = null;
                return;
            }
            long now = _clock();
            if (_pending.Expired(now))
            {
                DeclineParty();
                _notice = "Invitation expired. Ask the host for a new one.";
                _open = true;
                return;
            }
            if (!SafeEntry)
            {
                // A disconnect can strand this seat in its own blank screen.
                // A later Steam invite already occupies the new room, so the
                // ordinary empty-lobby escape cannot be used here.
                if (_abandonedDisplay && CampaignSession.GuestBlank && now >= _nextBlankCheck)
                {
                    _nextBlankCheck = now + LobbyRecovery.PollMs;
                    try
                    {
                        var api = Battles;
                        if (CampaignJoin.MayRestoreMenu(_abandonedDisplay, CampaignSession.GuestBlank, _uncertainJoin,
                            !CanJoinCampaign || CampaignSession.InCampaignScene, true,
                            api.Current && !api.Running && !api.Live && !api.Recovering && !api.Busy,
                            SteamUser.BLoggedOn() && Paired(_pending.Party)))
                        {
                            CampaignSession.RestoreGuestMenu();
                            if (CampaignSession.MainMenu)
                            {
                                _abandonedDisplay = false;
                                _notice = "Checking the new campaign invitation.";
                                return;
                            }
                        }
                    }
                    catch (Exception) { /* Recheck after the lobby has settled. */ }
                }
                _notice = _abandonedDisplay && CampaignSession.GuestBlank
                    ? "Waiting for the new lobby. Cancel connection to return to the main menu."
                    : ReturnForInvite;
                return;
            }
            if (!_pending.Due(now) || !Singleton<MenuSystemViewModel>.InstanceExists() ||
                !Singleton<FileManager>.InstanceExists()) return;
            var membership = LobbyRecovery.Membership.Unavailable;
            bool busy = true;
            try
            {
                if (SteamUser.BLoggedOn())
                {
                    membership = Membership(_pending.Party);
                    busy = Battles.Live || Battles.Busy || Battles.Recovering;
                }
            }
            catch (Exception) { /* Wait for Steam and the tactical plugin to finish initializing. */ }
            if (membership == LobbyRecovery.Membership.Replaced)
            {
                _pending = null;
                _notice = "Steam lobby changed. Ask the host for a new invitation.";
                return;
            }
            if (_pending.TryStart(now, membership, busy)) JoinSteam(_pending.Party.Invite);
        }

        private bool Offer(ulong lobby, string text, ulong sender)
        {
            var invite = CampaignInvite.Parse(text, SteamUser.GetSteamID().m_SteamID, sender);
            if (invite == null || !Friend(invite.Host)) return false;
            _pending = new CampaignJoin(lobby, invite, _clock());
            _notice = "Verifying the Steam campaign lobby...";
            _open = true;
            CancelInput();
            return true;
        }

        private MapConnection OpenSteam(CampaignInvite invite, bool host, string file, string terrain)
        {
            ulong other = host ? invite.Guest : invite.Host;
            if (!SteamUser.BLoggedOn() || SteamUser.GetSteamID().m_SteamID != (host ? invite.Host : invite.Guest)
                || !Friend(other)) throw new InvalidOperationException("Sign in to Steam and check your friends list.");
            SteamNetworkingUtils.InitRelayNetworkAccess();
            if (!host) AcceptParty(invite);
            if (_party == null || _party.Invite != invite || _party.Hosting != host)
                throw new InvalidOperationException("Steam lobby unavailable. Reconnect to the campaign.");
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
            string catalogue = MapCompatibility.Catalogue(host ? _world.State.Definition : _joining);
            var link = MapConnection.ViaPeer(new CampaignPeer(new SteamCampaignPeer(), invite, host),
                host, Version, () => MapCompatibility.Fingerprint(file, terrain, catalogue));
            try
            {
                if (host && !SteamMatchmaking.InviteUserToLobby(new CSteamID(_party.Lobby), new CSteamID(other)))
                    throw new InvalidOperationException("Steam could not send the invitation. Try again.");
                return link;
            }
            catch { link.Dispose(); throw; }
        }

        private void RefreshFriends()
        {
            CancelInput();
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
                _notice = _friends.Count > 0 ? "Invite one online Steam friend." : "No online friends. Refresh when your guest is online.";
            }
            catch (Exception) { _notice = "Steam unavailable. Sign in to Steam and refresh."; }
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
                GUILayout.Label("Steam Lobby   /   One invitation covers the campaign and battles.");
                GUILayout.Label("Use Steam transport with PvP off. Invite a friend below.");
                if (Button("Refresh Steam friends")) _refreshFriends = true;
                int first = _click.Count, row = 0;
                _friendScroll = GUILayout.BeginScrollView(_friendScroll, GUILayout.Height(Mathf.Min(160, Screen.height / 4)));
                foreach (var user in _friends)
                    if (Button($"Invite {user.Name}  ({user.Id})", revision: ++row))
                    {
                        try
                        {
                            if (HostRequirements(_session.State.Definition) is string issue) _notice = issue;
                            else
                            {
                                var invite = CampaignInvite.Create(SteamUser.GetSteamID().m_SteamID, user.Id, _session.State.Definition.Id);
                                CreateParty(invite);
                            }
                        }
                        catch (Exception) { _notice = "Unable to invite this friend. Check Steam and try again."; }
                    }
                GUILayout.EndScrollView();
                if (Event.current.type == EventType.Repaint) _click.Clip(first, LastArea());
                return;
            }
            if (_pending == null)
            {
                GUILayout.Label("Steam Lobby   /   Accept the host's invitation in Steam.");
                return;
            }
            if (_pending.Attempted && SafeEntry && Button("Retry connection")) _pending.Retry();
            if (Button("Cancel connection")) DeclineParty();
        }

        // Use the same local sources and editor IDs as the campaign picker.
        // Never build a path from an invitation.
        private static CampaignDefinition InvitedCampaign(string id)
        {
            GameFiles.UseModFolderFallback();
            if (CampaignInvite.Encoded(id) || id.StartsWith(MyCampaigns.IdPrefix, StringComparison.Ordinal))
            {
                foreach (string path in MyCampaigns.Files(MyCampaigns.Root(UnityEngine.Application.persistentDataPath)))
                {
                    string folder = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path));
                    if (CampaignInvite.Lookup(MyCampaigns.IdPrefix + folder) == id) return MyCampaigns.Load(path);
                }
                if (!CampaignInvite.Encoded(id)) return null;
            }
            var files = Singleton<FileManager>.Instance;
            foreach (string folder in files.GetDirectories(Patches.CampaignMenuPatch.CampaignsFolder))
            {
                string path = files.GetFiles(folder).FirstOrDefault(f => f.EndsWith("campaign.json"));
                if (path == null) continue;
                CampaignDefinition definition;
                try { definition = CampaignDefinition.Load(path); }
                catch (Exception) { continue; }
                if (CampaignInvite.Lookup(definition.Id) == id) return definition;
            }
            return null;
        }

        private void JoinSteam(CampaignInvite invite)
        {
            try
            {
                _joining = InvitedCampaign(invite.Campaign);
                if (CampaignInvite.Lookup(_joining?.Id) != invite.Campaign || _joining.comingSoon || _joining.lessons?.steps?.Count > 0)
                {
                    _notice = "The host's campaign is missing or unavailable for multiplayer. Check both installations.";
                    return;
                }
                Connect(false, steam: invite);
            }
            catch (Exception) { _notice = "Unable to load the matching campaign. Check the local files and retry."; }
        }
    }
}
