using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Steamworks;

namespace DynamicCampaignMod.Game.Session
{
    // Optional bridge to Seapower Multiplayer. It owns the lobby callbacks, player registry,
    // socket creation and mission transfer. Do not change its configuration or patch its code.
    internal sealed class BattleLobbyApi
    {
        private readonly Assembly _assembly;
        private readonly object _network;
        private const BindingFlags ReadFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        public BattleLobbyApi(Assembly assembly)
        {
            _assembly = assembly ?? throw new InvalidOperationException("Enable Seapower Multiplayer.");
            _network = TypeOf("NetworkManager").GetField("Instance").GetValue(null)
                ?? throw new InvalidOperationException("Wait for the multiplayer mod to load.");
        }

        private Type TypeOf(string name) => _assembly.GetType("SeapowerMultiplayer." + name, true);
        private object Property(string type, string name) => TypeOf(type).GetProperty(name).GetValue(null);
        private bool Flag(string name) => (bool)_network.GetType().GetProperty(name).GetValue(_network);
        private object Setting(string name)
        {
            var plugin = TypeOf("Plugin");
            var instance = plugin.GetField("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).GetValue(null);
            var entry = plugin.GetField(name, ReadFields).GetValue(instance);
            return entry.GetType().GetProperty("Value").GetValue(entry);
        }

        public bool Current => ReferenceEquals(_network, TypeOf("NetworkManager").GetField("Instance").GetValue(null));
        public bool Configured(bool host) => Current && Setting("CfgTransport") as string == "Steam" &&
            (!host || Setting("CfgPvP") is false);
        public ulong Lobby => ((CSteamID)Property("Transport.SteamLobbyManager", "LobbyId")).m_SteamID;
        public ulong Owner => ((CSteamID)Property("Transport.SteamLobbyManager", "HostSteamId")).m_SteamID;
        public bool Running => (bool)_network.GetType().GetField("_running", ReadFields).GetValue(_network);
        public bool Receiving => Property("SessionManager", "IsReceiving") is true;
        public bool Busy => Property("SessionManager", "SceneLoading") is true || Receiving;
        public bool Live => Property("SessionManager", "MissionIsLive") is true;
        public bool Established => Flag("IsEstablished");
        public string TransferState => Property("SimSyncManager", "CurrentState").ToString();
        public bool TransferStarted => TransferState != "Idle";
        public bool Recovering => Property("ReconnectManager", "IsFrozen") is true;

        // A matching lobby alone is insufficient. Never send a save to a different slot.
        public byte PartnerSlot(ulong expected)
        {
            if (!Flag("IsHost") || !Established) throw new InvalidOperationException();
            byte local = (byte)Property("PlayerRegistry", "LocalSlot");
            object team = Property("PlayerRegistry", "LocalTeam");
            static object Field(object player, string name) => player.GetType().GetField(name).GetValue(player);
            var peer = ((IEnumerable)Property("PlayerRegistry", "All")).Cast<object>().Single(player =>
                player != null && Field(player, "Connected") is true && (byte)Field(player, "Slot") != local);
            if (Field(peer, "Established") is not true || (ulong)Field(peer, "SteamId") != expected ||
                team == null || !team.Equals(Field(peer, "Team"))) throw new InvalidOperationException();
            return (byte)Field(peer, "Slot");
        }

        public void Park(bool host)
        {
            if (!Running) return;
            if (!Current || Flag("IsHost") != host || Busy || Recovering) throw new InvalidOperationException();
            _network.GetType().GetMethod("Stop", Type.EmptyTypes).Invoke(_network, null);
        }

        public void Start(bool host)
        {
            if (Running || Busy || Recovering || !Configured(host)) throw new InvalidOperationException();
            _network.GetType().GetMethod("StartTransport", new[] { typeof(bool) }).Invoke(_network, new object[] { host });
            if (!Running || Flag("IsHost") != host) throw new InvalidOperationException();
            // Stop clears the roster, but the previous mission can still be marked synchronized.
            // Clear that state on a fresh empty host before announcing this encounter to the guest.
            if (host && TransferStarted)
            {
                if (Flag("IsConnected") || Established || Busy) throw new InvalidOperationException();
                TypeOf("SimSyncManager").GetMethod("Reset", Type.EmptyTypes).Invoke(null, null);
                if (TransferStarted) throw new InvalidOperationException();
            }
        }

        public void Send(ulong guest)
        {
            var slot = PartnerSlot(guest);
            TypeOf("SessionManager").GetMethod("HostSendTo", new[] { typeof(byte) }).Invoke(null, new object[] { slot });
        }

        public void Leave() => TypeOf("Transport.SteamLobbyManager").GetMethod("LeaveLobby", Type.EmptyTypes).Invoke(null, null);
    }
}
