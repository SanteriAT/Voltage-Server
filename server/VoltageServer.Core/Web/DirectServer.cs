using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using VoltageServer.Security;
using CertificateRequest = Org.BouncyCastle.Tls.CertificateRequest;
using HashAlgorithm = Org.BouncyCastle.Tls.HashAlgorithm;

namespace VoltageServer.Web;

/// <summary>
/// The same API on the same TCP port, for phones whose app can't open the TLS connection of
/// <see cref="ApiServer"/> itself (a browser can't show its own certificate or accept this server's
/// there, but a WebRTC data channel does both). The first byte tells the two apart. Pairing uses the
/// same address and code:
/// <list type="number">
/// <item>The connection goes on only if its first packet is signed with a password that comes from an
/// active pairing code (<see cref="PairingKey"/>) or belongs to a paired phone; anything else is hung up
/// on without an answer.</item>
/// <item>DTLS: while pairing, the server shows the certificate made from the code, and after that its
/// own, which the phone pinned. The phone shows its own certificate, whose key can't be read out of it.
/// Unknown certificates are refused in the handshake unless a pairing code is active, exactly like in
/// <see cref="ApiServer"/>.</item>
/// <item>Requests then go through <see cref="ApiServer"/> itself, with the phone's certificate.</item>
/// </list>
/// Nothing here needs a domain name, a public certificate or another port.
/// </summary>
internal sealed class DirectServer(ServerIdentity identity, DeviceRegistry devices, Pairing pairing, ApiServer api)
{
    private const int MaxLinks = 64, MaxPacket = 2048;
    private const long MaxQueued = 20_000_000;
    private static readonly TimeSpan FirstPacket = TimeSpan.FromSeconds(10), Silence = TimeSpan.FromSeconds(30);

    private int _links;

    private string DevicePassword(string id) =>
        Convert.ToHexString(HMACSHA256.HashData(identity.ConnectionKey, Encoding.ASCII.GetBytes(id)))[..32];

    /// <summary>
    /// Whether a new connection is for this class (true) or TLS (false); null if it sent nothing. Leaves
    /// what it looked at to be read again. A TLS connection starts with 22; here each packet starts with
    /// its length in two bytes (RFC 4571), and the first one is always shorter than 512.
    /// </summary>
    public static async Task<bool?> IsDirectAsync(ConnectionContext connection)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(connection.ConnectionClosed);
        limit.CancelAfter(FirstPacket);
        try
        {
            var read = await connection.Transport.Input.ReadAsync(limit.Token);
            bool? direct = read.Buffer.IsEmpty ? null : read.Buffer.FirstSpan[0] < 2;
            connection.Transport.Input.AdvanceTo(read.Buffer.Start);
            return direct;
        }
        catch (Exception e) when (e is OperationCanceledException or IOException) { return null; }
    }

    /// <summary>Takes care of one connection until it ends.</summary>
    public async Task ServeAsync(ConnectionContext connection)
    {
        if (connection.RemoteEndPoint is not IPEndPoint peer) return;
        var stopping = connection.Features.Get<IConnectionLifetimeNotificationFeature>()?.ConnectionClosedRequested ?? default;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(connection.ConnectionClosed, stopping);
        limit.CancelAfter(FirstPacket);
        var link = new Link(this, peer, limit);
        var writing = link.WriteAsync(connection.Transport.Output);
        try
        {
            for (var going = true; going;)
            {
                var read = await connection.Transport.Input.ReadAsync(limit.Token);
                var rest = read.Buffer;
                while (going && rest.Length >= 2)
                {
                    var head = new byte[2];
                    rest.Slice(0, 2).CopyTo(head);
                    int length = BinaryPrimitives.ReadUInt16BigEndian(head);
                    if (length > MaxPacket) { going = false; break; }
                    if (rest.Length < 2 + length) break;
                    going = link.Receive(rest.Slice(2, length).ToArray());
                    rest = rest.Slice(2 + length);
                }
                connection.Transport.Input.AdvanceTo(rest.Start, rest.End);
                if (read.IsCompleted) going = false;
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException) { /* gone, silent or stopping */ }
        finally
        {
            await link.CloseAsync();
            // Let the last packets out, but don't wait for a phone that's gone.
            await Task.WhenAny(writing, Task.Delay(1000));
            connection.Abort();
        }
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var c = ~0u;
        foreach (var b in bytes)
        {
            c ^= b;
            for (var i = 0; i < 8; i++) c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320 : c >> 1;
        }
        return ~c;
    }

    /// <summary>The server's public address and what its name means now, as address:port. Never the local ones.</summary>
    private async Task<string[]> PublicAddressesAsync()
    {
        var (port, name) = (api.Port, api.PublicAddress?.Invoke() ?? "");
        if (name.Length == 0) return [];
        var all = new List<string> { $"{name}:{port}" };
        if (!IPAddress.TryParse(name.Trim('[', ']'), out _))
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                foreach (var ip in (await Dns.GetHostAddressesAsync(name, limit.Token)).Take(2))
                    all.Add(ip.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{ip}]:{port}" : $"{ip}:{port}");
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException or ArgumentException) { /* the name itself is enough for most phones */ }
        }
        return [.. all.Distinct()];
    }

    /// <summary>One connection. A thread does the handshake and then reads the phone's packets.</summary>
    private sealed class Link(DirectServer owner, IPEndPoint peer, CancellationTokenSource limit) : DatagramTransport
    {
        private readonly BlockingCollection<byte[]> _inbox = new(2000);
        private readonly Channel<byte[]> _outbox = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1000) { SingleReader = true });
        private readonly Lock _sending = new(), _answering = new();
        private readonly SemaphoreSlim _slots = new(16);
        private string? _name, _password;
        private PairingKey? _pairing;
        private X509Certificate2? _certificate;
        private DtlsTransport? _dtls;
        private Sctp? _sctp;
        private Task? _running;
        private volatile bool _stop;

        /// <summary>One packet from the phone. False means hang up.</summary>
        public bool Receive(byte[] packet)
        {
            if (packet.Length == 0) return _password != null;
            // The first byte tells STUN and DTLS apart (RFC 7983).
            if (packet[0] < 4)
            {
                var signed = AnswerCheck(packet);
                // The phone repeats its check every few seconds; none means it's gone.
                if (signed) limit.CancelAfter(Silence);
                return signed || _password != null;
            }
            if (_password == null) return false;
            if (packet[0] is >= 20 and < 64)
            {
                _inbox.TryAdd(packet);
                _running ??= Task.Factory.StartNew(Run, TaskCreationOptions.LongRunning);
            }
            return true;
        }

        public async Task WriteAsync(PipeWriter output)
        {
            try
            {
                while (await _outbox.Reader.WaitToReadAsync())
                {
                    while (_outbox.Reader.TryRead(out var packet))
                    {
                        BinaryPrimitives.WriteUInt16BigEndian(output.GetSpan(2), (ushort)packet.Length);
                        output.Advance(2);
                        output.Write(packet);
                    }
                    if ((await output.FlushAsync()).IsCompleted) return;
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or InvalidOperationException) { /* gone */ }
        }

        public async Task CloseAsync()
        {
            _stop = true;
            if (_running != null) await _running;
            _outbox.Writer.TryComplete();
            if (_password != null) Interlocked.Decrement(ref owner._links);
        }

        /// <summary>
        /// Answers the browser's connection check (STUN, RFC 8489) when it's signed with a password we gave.
        /// </summary>
        private bool AnswerCheck(ReadOnlySpan<byte> packet)
        {
            if (packet.Length < 20 || BinaryPrimitives.ReadUInt16BigEndian(packet) != 1 || BinaryPrimitives.ReadUInt32BigEndian(packet[4..]) != 0x2112A442) return false;
            string? user = null;
            var signature = -1;
            for (var at = 20; at + 4 <= packet.Length && signature < 0;)
            {
                int type = BinaryPrimitives.ReadUInt16BigEndian(packet[at..]), length = BinaryPrimitives.ReadUInt16BigEndian(packet[(at + 2)..]);
                if (at + 4 + length > packet.Length) return false;
                if (type == 6) user = Encoding.ASCII.GetString(packet.Slice(at + 4, length));
                if (type == 8 && length == 20) signature = at;
                at += 4 + ((length + 3) & ~3);
            }
            if (user == null || signature < 0) return false;

            var name = user.Split(':')[0];
            if (_name != null && name != _name) return false;
            // A connection keeps its password: the pairing one ends for others as soon as the code is used.
            var pairing = _password == null ? owner.FindPairing(name) : null;
            var password = _password ?? pairing?.Password ?? owner.FindPassword(name);
            if (password == null) return false;
            var key = Encoding.ASCII.GetBytes(password);
            var signed = packet[..signature].ToArray();
            BinaryPrimitives.WriteUInt16BigEndian(signed.AsSpan(2), (ushort)(signature - 20 + 24));
            if (!CryptographicOperations.FixedTimeEquals(HMACSHA1.HashData(key, signed), packet.Slice(signature + 4, 20))) return false;

            if (_password == null)
            {
                if (Interlocked.Increment(ref owner._links) > MaxLinks) { Interlocked.Decrement(ref owner._links); return false; }
                (_name, _password, _pairing) = (name, password, pairing);
            }

            var v4 = peer.Address.AddressFamily == AddressFamily.InterNetwork || peer.Address.IsIPv4MappedToIPv6;
            var ip = (v4 ? peer.Address.MapToIPv4() : peer.Address).GetAddressBytes();
            var signAt = 20 + 8 + ip.Length;
            var r = new byte[signAt + 24 + 8];
            BinaryPrimitives.WriteUInt16BigEndian(r, 0x0101);
            packet.Slice(4, 16).CopyTo(r.AsSpan(4));
            BinaryPrimitives.WriteUInt16BigEndian(r.AsSpan(20), 0x0020); // the address this server sees
            BinaryPrimitives.WriteUInt16BigEndian(r.AsSpan(22), (ushort)(4 + ip.Length));
            r[25] = (byte)(v4 ? 1 : 2);
            BinaryPrimitives.WriteUInt16BigEndian(r.AsSpan(26), (ushort)(peer.Port ^ 0x2112));
            for (var i = 0; i < ip.Length; i++) r[28 + i] = (byte)(ip[i] ^ packet[4 + i]);
            BinaryPrimitives.WriteUInt16BigEndian(r.AsSpan(2), (ushort)(signAt - 20 + 24));
            var mac = HMACSHA1.HashData(key, r.AsSpan(0, signAt));
            BinaryPrimitives.WriteUInt16BigEndian(r.AsSpan(signAt), 8);
            BinaryPrimitives.WriteUInt16BigEndian(r.AsSpan(signAt + 2), 20);
            mac.CopyTo(r, signAt + 4);
            BinaryPrimitives.WriteUInt16BigEndian(r.AsSpan(2), (ushort)(r.Length - 20));
            BinaryPrimitives.WriteUInt16BigEndian(r.AsSpan(signAt + 24), 0x8028); // fingerprint
            BinaryPrimitives.WriteUInt16BigEndian(r.AsSpan(signAt + 26), 4);
            BinaryPrimitives.WriteUInt32BigEndian(r.AsSpan(signAt + 28), Crc32(r.AsSpan(0, signAt + 24)) ^ 0x5354554E);
            Send(r);
            return true;
        }

        public int GetReceiveLimit() => 1500;
        public int GetSendLimit() => 1200;
        public int Receive(byte[] buf, int off, int len, int waitMillis) => Receive(buf.AsSpan(off, len), waitMillis);
        public int Receive(Span<byte> buffer, int waitMillis)
        {
            if (_stop) throw new IOException("Stopped");
            if (!_inbox.TryTake(out var p, Math.Clamp(waitMillis, 1, 250))) return -1;
            var n = Math.Min(p.Length, buffer.Length);
            p.AsSpan(0, n).CopyTo(buffer);
            return n;
        }
        public void Send(byte[] buf, int off, int len) => Send(buf.AsSpan(off, len));
        // A full outbox works like a lost packet: it's sent again later.
        public void Send(ReadOnlySpan<byte> buffer) => _outbox.Writer.TryWrite(buffer.ToArray());
        public void Close() { }

        private void Run()
        {
            try
            {
                _dtls = new DtlsServerProtocol().Accept(new Handshake(owner, _name!, _pairing, c => _certificate = c), this);
                _sctp = new Sctp(p => { lock (_sending) _dtls.Send(p, 0, p.Length); }, (stream, data) => Task.Run(() => Answer(stream, data)));
                var buffer = new byte[2048];
                var paired = false;
                var checkedAt = 0L;
                while (!_stop && !_sctp.Closed)
                {
                    var n = _dtls.Receive(buffer, 0, buffer.Length, 50);
                    if (n > 0) _sctp.Receive(buffer.AsSpan(0, n));
                    _sctp.Tick();
                    var now = Environment.TickCount64;
                    if (now - checkedAt < 1000) continue;
                    checkedAt = now;
                    // Removed on the Phones tab: hang up.
                    if (owner.IsPaired(_certificate)) paired = true;
                    else if (paired || !owner.PairingOpen) break;
                }
            }
            catch (Exception e) when (e is IOException or TlsException or InvalidOperationException or CryptographicException or ObjectDisposedException) { /* gone or refused */ }
            finally
            {
                _stop = true;
                try { lock (_sending) _dtls?.Close(); } catch (Exception e) when (e is IOException or ObjectDisposedException) { }
                try { limit.CancelAfter(0); } catch (ObjectDisposedException) { }
            }
        }

        private async Task Answer(ushort stream, byte[] message)
        {
            await _slots.WaitAsync();
            try
            {
                using var json = JsonDocument.Parse(message);
                var q = json.RootElement;
                var id = q.GetProperty("id").GetInt32();
                while (_sctp!.Queued > MaxQueued && !_stop) await Task.Delay(50);
                if (_stop) return;
                var (status, type, body) = await owner.HandleAsync(q.GetProperty("method").GetString() ?? "", q.GetProperty("path").GetString() ?? "",
                    q.TryGetProperty("token", out var t) ? t.GetString() : null,
                    q.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.Object ? Encoding.UTF8.GetBytes(b.GetRawText()) : null,
                    _certificate!, peer.Address);
                // A phone that just paired gets what its next connections need.
                var next = status == 200 && q.GetProperty("path").GetString() == "/pair" ? await owner.NextAsync(_certificate) : null;
                var head = JsonSerializer.SerializeToUtf8Bytes(new { id, status, type, length = body.Length, next });
                lock (_answering)
                {
                    _sctp.Send(stream, Sctp.Text, head);
                    for (var at = 0; at < body.Length; at += 16_000)
                        _sctp.Send(stream, Sctp.Binary, body.AsSpan(at, Math.Min(16_000, body.Length - at)));
                }
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IOException or TlsException) { /* not from our app, or gone */ }
            finally { _slots.Release(); }
        }
    }

    private PairingKey? FindPairing(string name) => pairing.FindKey(name);
    private string? FindPassword(string name) => devices.Exists(name) ? DevicePassword(name) : null;
    private bool IsPaired(X509Certificate2? certificate) => devices.Find(certificate) != null;
    private bool PairingOpen => pairing.WindowOpen;
    private Task<(int Status, string? Type, byte[] Body)> HandleAsync(string method, string target, string? token, byte[]? body, X509Certificate2 certificate, IPAddress from) =>
        api.HandleAsync(method, target, token, body, certificate, from);
    private async Task<object?> NextAsync(X509Certificate2? certificate) => devices.Find(certificate) is { } d
        ? new { password = DevicePassword(d.Id), certificate = Convert.ToHexString(identity.CertificateHash), addresses = await PublicAddressesAsync() } : null;
    private X509Certificate2 Certificate => identity.Certificate;

    /// <summary>The same gate as for phones: a registered device, or anyone while a pairing code is active.</summary>
    private bool Accepts(X509Certificate2 certificate, string name) => devices.Find(certificate) is { } device
        ? !devices.Exists(name) || device.Id == name
        : pairing.WindowOpen && !devices.Exists(name);

    private sealed class Handshake(DirectServer owner, string name, PairingKey? pairing, Action<X509Certificate2> accepted) : DefaultTlsServer(new BcTlsCrypto(new SecureRandom()))
    {
        private static SignatureAndHashAlgorithm EcdsaSha256 => SignatureAndHashAlgorithm.GetInstance(HashAlgorithm.sha256, SignatureAlgorithm.ecdsa);

        protected override ProtocolVersion[] GetSupportedVersions() => ProtocolVersion.DTLSv12.Only();
        protected override int[] GetSupportedCipherSuites() =>
            [CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256, CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384, CipherSuite.TLS_ECDHE_ECDSA_WITH_CHACHA20_POLY1305_SHA256];
        public override int GetHandshakeTimeoutMillis() => 10_000;

        protected override TlsCredentialedSigner GetECDsaSignerCredentials() => pairing != null
            ? new BcDefaultTlsCredentialedSigner(new TlsCryptoParameters(m_context), (BcTlsCrypto)Crypto, pairing.PrivateKey,
                new Certificate([Crypto.CreateCertificate(pairing.Certificate)]), EcdsaSha256)
            : new DefaultTlsCredentialedSigner(new TlsCryptoParameters(m_context), new KeySigner(owner.Certificate),
                new Certificate([Crypto.CreateCertificate(owner.Certificate.RawData)]), EcdsaSha256);

        public override CertificateRequest GetCertificateRequest() => new([ClientCertificateType.ecdsa_sign], [EcdsaSha256], null);

        public override void NotifyClientCertificate(Certificate chain)
        {
            if (chain == null || chain.IsEmpty) throw new TlsFatalAlert(AlertDescription.bad_certificate);
            var certificate = X509CertificateLoader.LoadCertificate(chain.GetCertificateAt(0).GetEncoded());
            if (!owner.Accepts(certificate, name)) throw new TlsFatalAlert(AlertDescription.bad_certificate);
            accepted(certificate);
        }
    }

    /// <summary>Signs with the server's key without taking the key out of Windows.</summary>
    private sealed class KeySigner(X509Certificate2 certificate) : TlsSigner
    {
        public byte[] GenerateRawSignature(SignatureAndHashAlgorithm algorithm, byte[] hash)
        {
            using var key = certificate.GetECDsaPrivateKey()!;
            return key.SignHash(hash, DSASignatureFormat.Rfc3279DerSequence);
        }

        public TlsStreamSigner? GetStreamSigner(SignatureAndHashAlgorithm algorithm) => null;
    }
}
