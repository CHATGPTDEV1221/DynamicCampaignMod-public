using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Invitations may appear on the game's command line. No password, key or path belongs here.
    internal sealed class CampaignInvite
    {
        private const string Prefix = "+dcmcoop1:";
        public readonly ulong Host, Guest;
        public readonly Guid Session;
        public readonly string Campaign;

        private CampaignInvite(ulong host, ulong guest, Guid session, string campaign)
        {
            Host = host;
            Guest = guest;
            Session = session;
            Campaign = campaign;
        }

        public static CampaignInvite Create(ulong host, ulong guest, string campaign)
        {
            string key = Lookup(campaign);
            if (host == 0 || guest == 0 || guest == host || key == null)
                throw new ArgumentException("Select a friend and a campaign with a valid ID.");
            return new CampaignInvite(host, guest, Guid.NewGuid(), key);
        }

        // Campaign definitions permit Unicode. The invite is still a bounded
        // ASCII token, compared only to independently enumerated local IDs.
        private const string Hashed = "dcm_lookup_";
        internal static bool Encoded(string key) => key?.StartsWith(Hashed, StringComparison.Ordinal) == true;
        internal static string Lookup(string localId)
        {
            if (string.IsNullOrWhiteSpace(localId) || localId == "." || localId == "..") return null;
            if (ValidId(localId) && !Encoded(localId)) return localId;
            foreach (char c in localId)
                if (char.IsControl(c) || c == '/' || c == '\\' || c == ':') return null;
            return Hashed + MapLayers.Hash(localId).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static bool ValidId(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 128) return false;
            foreach (char c in value)
                if (!(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' ||
                      c == '-' || c == '_' || c == '.')) return false;
            return value != "." && value != "..";
        }

        public string Encode() => FormattableString.Invariant($"{Prefix}{Host}:{Guest}:{Session:N}:{Campaign}");

        public static CampaignInvite Parse(string text, ulong local, ulong? sender)
        {
            if (local == 0 || text == null || text.Length >= 256 || !text.StartsWith(Prefix, StringComparison.Ordinal))
                return null;
            var fields = text.Substring(Prefix.Length).Split(':');
            if (fields.Length != 4 || !ulong.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out ulong host)
                || host == 0 || host == local || sender.HasValue && host != sender.Value
                || fields[1] != local.ToString(CultureInfo.InvariantCulture)
                || !Guid.TryParseExact(fields[2], "N", out Guid id) || id == Guid.Empty || !ValidId(fields[3]))
                return null;
            return new CampaignInvite(host, local, id, fields[3]);
        }

        // A fresh channel per invitation keeps outstanding packets out of subsequent games.
        public int Channel => 0x44000000 | (BitConverter.ToInt32(Session.ToByteArray(), 0) & 0x00ffffff);
    }

    // Created only for a lobby Steam has already joined. Its member list can
    // arrive later than the invitation, especially on a cold game launch.
    internal sealed class CampaignJoin
    {
        internal readonly BattleParty Party;
        private readonly long _expires;
        private long _next;
        internal bool Attempted { get; private set; }

        internal CampaignJoin(ulong lobby, CampaignInvite invite, long now)
        {
            Party = new BattleParty(lobby, invite, false);
            _expires = now + 300_000;
        }

        // An accepted invite may wait for a menu without taking over a
        // campaign setup, another map or a tactical scene. Returning from
        // this seat's own mission intentionally has no main-menu step.
        internal static bool SafeEntry(bool returning, bool mainMenu, bool campaignScene, bool campaign,
            bool tactical, bool interrupted) =>
            !interrupted && !campaignScene && !campaign && !tactical && (returning || mainMenu);

        internal static bool MayRestoreMenu(bool abandoned, bool ownedBlank, bool uncertainTransfer,
            bool busy, bool pendingInvite, bool idleTransport, bool verifiedReplacement = false) =>
            abandoned && ownedBlank && !uncertainTransfer && !busy && idleTransport &&
            (!pendingInvite || verifiedReplacement);

        internal bool MayOpen(BattleParty party, long now, bool safe) =>
            Attempted && !Expired(now) && ReferenceEquals(party, Party) && safe;

        internal bool Expired(long now) => now >= _expires;
        internal bool Due(long now) => now >= _next && !Expired(now);

        internal bool TryStart(long now, LobbyRecovery.Membership membership, bool busy)
        {
            if (!Due(now)) return false;
            _next = now + (Attempted ? 1000 : LobbyRecovery.PollMs);
            if (Attempted || busy || membership != LobbyRecovery.Membership.Verified) return false;
            Attempted = true;
            return true;
        }

        internal void Retry()
        {
            Attempted = false;
            _next = 0;
        }
    }

    // The platform supplies authenticated, ordered, reliable messages. MapTransport still owns
    // record authentication, sequence numbers and size limits, as in the loopback tests.
    internal interface ICampaignChannel
    {
        bool TrySend(ulong recipient, int channel, byte[] packet);
        bool Receive(int channel, out ulong sender, out byte[] packet);
        void Close(ulong recipient, int channel);
    }

    internal sealed class CampaignPeer : Stream
    {
        internal const int PacketLimit = 64 * 1024;
        private readonly object _gate = new object();
        private readonly ICampaignChannel _channel;
        private readonly ulong _remote;
        private readonly int _number;
        private readonly byte[] _tag;
        private bool _closed;
        private byte[] _packet;
        private int _offset;

        public CampaignPeer(ICampaignChannel channel, CampaignInvite invite, bool host)
        {
            _channel = channel;
            _remote = host ? invite.Guest : invite.Host;
            _number = invite.Channel;
            _tag = invite.Session.ToByteArray();
        }

        // Only the invited Steam account can request the key. Exchange it over Steam's
        // encrypted connection, after the guest joins, never through presence or a lobby.
        internal byte[] Open(bool host)
        {
            if (host)
            {
                var hello = Next(300000);
                if (hello.Length != _tag.Length + 1 || hello[_tag.Length] != 1)
                    throw new InvalidDataException("Invalid campaign greeting.");
                byte[] key = new byte[32];
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(key);
                Write(key, 0, key.Length);
                return key;
            }
            Write(new byte[] { 1 }, 0, 1);
            var welcome = Next(30000);
            if (welcome.Length != _tag.Length + 32) throw new InvalidDataException("Invalid campaign greeting.");
            byte[] result = new byte[32];
            Buffer.BlockCopy(welcome, _tag.Length, result, 0, result.Length);
            return result;
        }

        private byte[] Next(int timeout)
        {
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < timeout)
            {
                lock (_gate)
                {
                    if (_closed) throw new ObjectDisposedException(nameof(CampaignPeer));
                    if (_channel.Receive(_number, out ulong from, out byte[] bytes) && from == _remote &&
                        bytes != null && bytes.Length > _tag.Length && bytes.Length <= PacketLimit)
                    {
                        int i = 0;
                        while (i < _tag.Length && _tag[i] == bytes[i]) i++;
                        if (i == _tag.Length) return bytes;
                    }
                }
                Thread.Sleep(CampaignTiming.ReceivePollMilliseconds);
            }
            throw new InvalidDataException("Steam invitation or connection timed out. Send a new invite.");
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0) return 0;
            if (_packet == null || _offset == _packet.Length)
            {
                _packet = Next(30000);
                _offset = _tag.Length;
            }
            int n = Math.Min(count, _packet.Length - _offset);
            Buffer.BlockCopy(_packet, _offset, buffer, offset, n);
            _offset += n;
            return n;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            var timer = Stopwatch.StartNew();
            while (count > 0)
            {
                int n = Math.Min(count, PacketLimit - _tag.Length);
                var bytes = new byte[_tag.Length + n];
                Buffer.BlockCopy(_tag, 0, bytes, 0, _tag.Length);
                Buffer.BlockCopy(buffer, offset, bytes, _tag.Length, n);
                while (true)
                {
                    lock (_gate)
                    {
                        if (_closed) throw new ObjectDisposedException(nameof(CampaignPeer));
                        if (_channel.TrySend(_remote, _number, bytes)) break;
                    }
                    if (timer.ElapsedMilliseconds >= 15000)
                        throw new InvalidDataException("Steam link too slow. Reconnect to refresh the map.");
                    Thread.Sleep(10);
                }
                count -= n;
                offset += n;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                lock (_gate)
                {
                    if (_closed) return;
                    _closed = true;
                    _channel.Close(_remote, _number);
                }
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
