using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;

namespace DynamicCampaignMod.Core.Multiplayer
{
    internal sealed class MapMessage
    {
        public MapFrame Frame;
        public MapRequest Request;
        public MapReply Reply;
        public ReportPacket Report;
        public string Version, Content, Layers, Fronts;
        public MapLayers.MarkerPatch MarkerChanges;
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool Rejoin;
        public bool Resync, SameBases, SameTracks, SameAir, SameAdmiralty, SamePrompts;
        public long Previous, SyncId;
        public int[] Retained;
        public string Digest;
        [JsonIgnore] internal MapFrame Baseline;
        [JsonIgnore] internal int ReceivedBytes;
        [JsonIgnore] internal long Arrived;

        internal bool Allowed(bool host)
        {
            if (Version != null || Content != null || SyncId < 0 || Previous < 0) return false;
            if (Report != null)
                return Frame == null && Request == null && Reply == null && !Rejoin && !Resync &&
                    SyncId == 0 && Previous == 0 && Retained == null && MarkerChanges == null &&
                    Digest == null && Layers == null && Fronts == null && !SameBases && !SameTracks &&
                    !SameAir && !SameAdmiralty && !SamePrompts && Report.Valid(host);
            if (Rejoin && (!host || !Resync)) return false;
            if (MarkerChanges != null && (Frame == null || Previous == 0 || Fronts != null ||
                !MarkerChanges.Bounded)) return false;
            if (Frame != null) return !host && !Resync && Reply == null && Request == null &&
                (Previous == 0 ? Retained == null : SyncId == 0 && Retained != null);
            if (Previous != 0 || Retained != null || Digest != null || Layers != null || Fronts != null ||
                SameBases || SameTracks || SameAir || SameAdmiralty || SamePrompts) return false;
            if (Resync) return host && Request == null && Reply == null && SyncId > 0;
            if (SyncId != 0) return false;
            if (Request != null) return host && Reply == null;
            return Reply == null || !host;
        }
    }

    internal sealed class MapTransport : IDisposable
    {
        internal const int Limit = 1024 * 1024;
        internal const int PayloadLimit = Limit - 48;
        internal const string TooLarge = "Campaign map too large to share. The host can continue alone or load a smaller save.";
        private readonly Stream _stream;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly byte[] _mac, _key;
        private readonly bool _host;
        private long _written, _read;

        public MapTransport(Stream stream, byte[] invitation, bool host)
        {
            if (invitation == null || invitation.Length != 32) throw new ArgumentException("Invalid invitation.");
            _stream = stream;
            _host = host;
            _mac = new byte[16];
            _key = new byte[16];
            Buffer.BlockCopy(invitation, 0, _mac, 0, 16);
            Buffer.BlockCopy(invitation, 16, _key, 0, 16);
        }

        // RFC 7518 section 5.2.3, A128CBC-HS256. Each invitation authenticates one connection.
        // The direction and implicit sequence number are authenticated alongside the IV and ciphertext.
        private byte[] Tag(byte[] record, bool fromHost, long sequence)
        {
            int length = record.Length - 16;
            byte[] input = new byte[9 + length + 8];
            input[0] = fromHost ? (byte)1 : (byte)0;
            Buffer.BlockCopy(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(sequence)), 0, input, 1, 8);
            Buffer.BlockCopy(record, 0, input, 9, length);
            input[input.Length - 1] = 72; // Nine bytes of associated data, in bits.
            using var mac = new HMACSHA256(_mac);
            return mac.ComputeHash(input);
        }

        internal static JsonSerializer Serializer() => new JsonSerializer
        {
            TypeNameHandling = TypeNameHandling.None, MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
            MaxDepth = 20, MissingMemberHandling = MissingMemberHandling.Error, CheckAdditionalContent = true,
            NullValueHandling = NullValueHandling.Ignore
        };

        internal static byte[] Encode(MapMessage message)
        {
            byte[] bytes = Utf8.GetBytes(MapJson.Pack(message));
            if (bytes.Length > PayloadLimit) throw new InvalidDataException(TooLarge);
            return bytes;
        }

        public void Send(MapMessage message) => SendEncoded(Encode(message));

        internal void SendEncoded(byte[] bytes)
        {
            using var aes = Aes.Create();
            aes.GenerateIV();
            using var encrypt = aes.CreateEncryptor(_key, aes.IV);
            byte[] cipher = encrypt.TransformFinalBlock(bytes, 0, bytes.Length);
            var record = new byte[32 + cipher.Length];
            Buffer.BlockCopy(aes.IV, 0, record, 0, 16);
            Buffer.BlockCopy(cipher, 0, record, 16, cipher.Length);
            Buffer.BlockCopy(Tag(record, _host, checked(++_written)), 0, record, record.Length - 16, 16);
            byte[] size = BitConverter.GetBytes(IPAddress.HostToNetworkOrder(record.Length));
            _stream.Write(size, 0, size.Length);
            _stream.Write(record, 0, record.Length);
            _stream.Flush();
        }

        private byte[] Read(int count)
        {
            if (count < 1 || count > Limit) throw new InvalidDataException("Invalid message size.");
            var bytes = new byte[count];
            for (int offset = 0; offset < count;)
            {
                int read = _stream.Read(bytes, offset, count - offset);
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
            return bytes;
        }

        public MapMessage Receive()
        {
            int length = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(Read(4), 0));
            if (length < 48 || length % 16 != 0) throw new InvalidDataException("Invalid record.");
            var record = Read(length);
            var tag = Tag(record, !_host, checked(++_read));
            int difference = 0;
            for (int i = 0; i < 16; i++) difference |= tag[i] ^ record[length - 16 + i];
            if (difference != 0) throw new InvalidDataException("Authentication failed.");
            byte[] iv = new byte[16];
            Buffer.BlockCopy(record, 0, iv, 0, 16);
            using var aes = Aes.Create();
            using var decrypt = aes.CreateDecryptor(_key, iv);
            byte[] decoded = decrypt.TransformFinalBlock(record, 16, length - 32);
            using var text = new StringReader(Utf8.GetString(decoded));
            using var json = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None };
            var message = Serializer().Deserialize<MapMessage>(json) ?? throw new InvalidDataException("Missing map update.");
            message.ReceivedBytes = decoded.Length;
            return message;
        }

        public void Dispose() => _stream.Dispose();
    }

    // One peer per private invitation. The host never accepts a second connection on the same code.
    internal sealed class MapConnection : IDisposable
    {
        private const int InboxLimit = 64;
        private const int InboxBytes = 16 * 1024 * 1024;
        private int _inBytes;
        private bool _readerWaiting;
        internal bool ReaderWaiting { get { lock (_in) return _readerWaiting; } }
        public bool Backlogged { get { lock (_in) return _in.Count > 0 || _readerWaiting; } }
        public long QueueAge { get { lock (_in) return _in.Count == 0 ? 0 : MapClient.Milliseconds() - _in.Peek().Arrived; } }
        private readonly OutboundQueue _out = new();
        private long _lastPacket;
        internal long PacketAge => Math.Max(0, MapClient.Milliseconds() - Interlocked.Read(ref _lastPacket));
        internal long SendAge => _out.Age(MapClient.Milliseconds());
        internal bool Congested => _out.Count >= 4 || SendAge >= 600;
        internal bool HasRoom => Connected && !_closed && _out.HasRoom;
        private readonly Queue<MapMessage> _in = new Queue<MapMessage>();
        private readonly object _gate = new object();
        private TcpListener _listener;
        private TcpClient _client;
        private CampaignPeer _peer;
        private volatile bool _closed;
        public volatile bool Connected;
        public volatile string Error, Code;
        public volatile int Port;

        // The socket transport is reserved for the local regression suite.
        private static IPAddress LocalAddress(string address)
        {
            if (address != "127.0.0.1") throw new ArgumentException("Loopback only.", nameof(address));
            return IPAddress.Loopback;
        }

        public static MapConnection Host(string address, int port, string version, Func<string> content = null)
        {
            var connection = new MapConnection();
            var listener = new TcpListener(LocalAddress(address), port);
            listener.Start(1);
            connection._listener = listener;
            connection.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            connection.Start(() =>
            {
                string digest = content?.Invoke();
                byte[] random = new byte[32];
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(random);
                connection.Code = Convert.ToBase64String(random);
                using var peer = listener.AcceptTcpClient();
                listener.Stop();
                connection.Attach(peer);
                using var transport = new MapTransport(peer.GetStream(), random, true);
                connection.Welcome(transport, version, digest);
            });
            return connection;
        }

        public static MapConnection Join(string address, int port, string code, string version, Func<string, bool> accepts = null)
        {
            var ip = LocalAddress(address);
            var key = Convert.FromBase64String(code.Trim());
            if (key.Length != 32)
                throw new ArgumentException("Paste the full invitation code.");
            var connection = new MapConnection();
            connection.Start(() =>
            {
                using var peer = new TcpClient();
                connection.Attach(peer);
                if (!peer.ConnectAsync(ip, port).Wait(10000)) throw new TimeoutException();
                using var transport = new MapTransport(peer.GetStream(), key, false);
                connection.Introduce(transport, version, accepts);
            });
            return connection;
        }

        public static MapConnection ViaPeer(CampaignPeer peer, bool host, string version, Func<string> fingerprint)
        {
            var link = new MapConnection { _peer = peer };
            link.Start(() =>
            {
                string digest = fingerprint();
                if (string.IsNullOrEmpty(digest)) throw new InvalidDataException("Missing campaign fingerprint.");
                using var transport = new MapTransport(peer, peer.Open(host), host);
                if (host) link.Welcome(transport, version, digest);
                else link.Introduce(transport, version, content => content == digest);
            });
            return link;
        }

        private void Welcome(MapTransport transport, string version, string digest)
        {
            var remote = transport.Receive().Version;
            if (remote != version)
            {
                transport.Send(new MapMessage { Version = version });
                throw new InvalidDataException(MapCompatibility.Mismatch(version, remote));
            }
            Code = null;
            transport.Send(new MapMessage { Version = version, Content = digest });
            if (digest != null && transport.Receive().Content != digest)
                throw new InvalidDataException("Campaign or terrain mismatch.");
            Pump(transport, true);
        }

        private void Introduce(MapTransport transport, string version, Func<string, bool> accepts)
        {
            transport.Send(new MapMessage { Version = version });
            var welcome = transport.Receive();
            if (welcome.Version != version)
                throw new InvalidDataException(MapCompatibility.Mismatch(version, welcome.Version));
            if (welcome.Content != null || accepts != null)
            {
                bool match = welcome.Content != null && accepts?.Invoke(welcome.Content) == true;
                transport.Send(new MapMessage { Content = match ? welcome.Content : null });
                if (!match) throw new InvalidDataException("Campaign or terrain mismatch.");
            }
            Pump(transport, false);
        }

        private void Attach(TcpClient client)
        {
            lock (_gate)
            {
                if (_closed) throw new ObjectDisposedException(nameof(MapConnection));
                _client = client;
                client.NoDelay = true;
                client.ReceiveTimeout = client.SendTimeout = 15000;
            }
        }

        private void Start(Action action)
        {
            new Thread(() =>
            {
                try { action(); }
                catch (Exception failure)
                {
                    if (!_closed) Error = failure is InvalidDataException ? failure.Message :
                        "Link closed (" + failure.GetType().Name + "). Check the Steam lobby and invite again.";
                }
                finally { Dispose(); }
            }) { IsBackground = true, Name = "Campaign link" }.Start();
        }

        private void Pump(MapTransport transport, bool host)
        {
            lock (_gate)
            {
                if (_closed) return;
                Interlocked.Exchange(ref _lastPacket, MapClient.Milliseconds());
                Connected = true;
            }
            Start(() =>
            {
                while (!_closed)
                {
                    // Idle heartbeats keep the channel alive during tactical scene changes.
                    var payload = _out.Take(3000);
                    if (_closed) return;
                    if (payload == null) transport.Send(new MapMessage());
                    else transport.SendEncoded(payload);
                    _out.Written();
                }
            });
            while (!_closed)
            {
                var message = transport.Receive();
                if (!message.Allowed(host)) throw new InvalidDataException("Unexpected campaign message.");
                Interlocked.Exchange(ref _lastPacket, MapClient.Milliseconds());
                if (!message.Resync && message.Request == null && message.Frame == null && message.Reply == null &&
                    message.Report == null) continue;
                Enqueue(message);
            }
        }

        // Only the dedicated transport reader waits. Keep the decoded queue
        // bounded and ordered if receipts and a long delta chain arrive while
        // Unity is stalled. Never drop an intermediate dependency to make room.
        internal void Enqueue(MapMessage message)
        {
            message.Arrived = MapClient.Milliseconds();
            lock (_in)
            {
                // Preserve the full picture marking a phase change, replies and
                // requested snapshots. The next full frame needs no older deltas.
                if ((_in.Count >= InboxLimit - MapUpdates.MaxFramesBetweenSnapshots || _inBytes + message.ReceivedBytes > InboxBytes) &&
                    message.Frame != null && message.Previous == 0 && message.Digest != null)
                {
                    for (int i = _in.Count; i > 0; --i)
                    {
                        var old = _in.Dequeue();
                        if (old.Frame == null || old.Request != null || old.Reply != null || old.Resync ||
                            old.SyncId != 0 || old.Frame.Session != message.Frame.Session ||
                            old.Previous == 0 && old.Frame.PhaseId != message.Frame.PhaseId ||
                            old.Frame.Revision >= message.Frame.Revision)
                            _in.Enqueue(old);
                        else _inBytes -= old.ReceivedBytes;
                    }
                }
                while (!_closed && (_in.Count >= InboxLimit || _inBytes + message.ReceivedBytes > InboxBytes))
                {
                    long remaining = 10000 - (MapClient.Milliseconds() - message.Arrived);
                    if (remaining <= 0) throw new InvalidDataException("Campaign queue full. Reconnect to refresh.");
                    _readerWaiting = true;
                    try { Monitor.Wait(_in, (int)remaining); }
                    finally { _readerWaiting = false; }
                }
                if (_closed) return;
                _inBytes += message.ReceivedBytes;
                _in.Enqueue(message);
            }
        }

        internal MapRequest TakeDisplayProof()
        {
            lock (_in)
            {
                if (_in.Count == 0 || _in.Peek().Request?.Action != "displayed") return null;
                var message = _in.Dequeue();
                _inBytes -= message.ReceivedBytes;
                Monitor.Pulse(_in);
                return message.Request;
            }
        }

        public bool TryRead(out MapMessage message)
        {
            lock (_in)
            {
                message = _in.Count == 0 ? null : _in.Dequeue();
                if (message != null)
                {
                    _inBytes -= message.ReceivedBytes;
                    Monitor.Pulse(_in);
                }
                return message != null;
            }
        }
        public void Send(MapMessage message) => TrySend(message);

        internal bool TrySend(MapMessage message)
        {
            if (!Connected || _closed) return false;
            if (_out.Add(message, MapClient.Milliseconds())) return true;
            Error = "Link too slow. Reconnect to refresh the map.";
            Dispose();
            return false;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_closed) return;
                _closed = true;
                lock (_in) Monitor.PulseAll(_in);
                _out.Close();
                Connected = false;
                _listener?.Stop();
                _client?.Close();
                _peer?.Dispose();
            }
        }
    }
}
