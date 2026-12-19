using System;
using System.IO;
using System.Runtime.InteropServices;
using DynamicCampaignMod.Core.Multiplayer;
using Steamworks;

namespace DynamicCampaignMod.Game.Session
{
    // Seapower Multiplayer owns tactical lobbies and SteamNetworkingSockets. Only use the
    // Messages API here, and never close the user's whole Steam session or pump callbacks.
    internal sealed class SteamCampaignPeer : ICampaignChannel
    {
        private readonly IntPtr[] _one = new IntPtr[1];
        private bool _first = true;

        private static SteamNetworkingIdentity Identity(ulong id)
        {
            SteamNetworkingIdentity peer = default;
            peer.SetSteamID64(id);
            return peer;
        }

        public bool TrySend(ulong recipient, int channel, byte[] packet)
        {
            var to = Identity(recipient);
            int flags = Constants.k_nSteamNetworkingSend_ReliableNoNagle;
            if (_first) flags |= Constants.k_nSteamNetworkingSend_AutoRestartBrokenSession;
            var pin = GCHandle.Alloc(packet, GCHandleType.Pinned);
            try
            {
                var result = SteamNetworkingMessages.SendMessageToUser(ref to, pin.AddrOfPinnedObject(),
                    (uint)packet.Length, flags, channel);
                if (result == EResult.k_EResultLimitExceeded) return false;
                if (result != EResult.k_EResultOK)
                    throw new InvalidDataException("Steam connection failed. Send a fresh campaign invite.");
                _first = false;
                return true;
            }
            finally { pin.Free(); }
        }

        public bool Receive(int channel, out ulong sender, out byte[] packet)
        {
            packet = null;
            sender = 0;
            int count = SteamNetworkingMessages.ReceiveMessagesOnChannel(channel, _one, 1);
            if (count < 0) throw new IOException("Steam channel unavailable.");
            if (count == 0) return false;
            try
            {
                var msg = SteamNetworkingMessage_t.FromIntPtr(_one[0]);
                if (msg.m_nChannel != channel || msg.m_cbSize <= 0 || msg.m_cbSize > CampaignPeer.PacketLimit ||
                    msg.m_pData == IntPtr.Zero) return false;
                sender = msg.m_identityPeer.GetSteamID64();
                if (sender == 0) return false;
                packet = new byte[msg.m_cbSize];
                Marshal.Copy(msg.m_pData, packet, 0, packet.Length);
                return true;
            }
            finally { SteamNetworkingMessage_t.Release(_one[0]); }
        }

        public void Close(ulong recipient, int channel)
        {
            try
            {
                var to = Identity(recipient);
                SteamNetworkingMessages.CloseChannelWithUser(ref to, channel);
            }
            catch (Exception) { /* Steam may already have shut down with the game. */ }
        }
    }
}
