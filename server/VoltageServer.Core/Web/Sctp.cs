using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace VoltageServer.Web;

/// <summary>
/// The part of SCTP (RFC 9260) and its data channel handshake (RFC 8832) that one reliable, ordered
/// browser data channel needs. It runs inside DTLS, so only a device that got through the handshake
/// in <see cref="DirectServer"/> can send anything here.
/// </summary>
internal sealed class Sctp(Action<byte[]> sendPacket, Action<ushort, byte[]> onMessage)
{
    /// <summary>Payload types (RFC 8831).</summary>
    public const uint Text = 51, Binary = 53;
    private const uint Control = 50;
    private const int FragmentSize = 1100, MaxIncoming = 128 * 1024, Window = 1 << 20;
    // Kept small, so on a slow network the phone's connection checks don't wait behind a big picture.
    private const int MaxInFlight = 128 * 1024;

    private sealed class Outgoing
    {
        public uint Tsn;
        public byte[] Chunk = [];
        public long SentAt;
        public int Missing, Sends;
        public bool Acked, InFlight;
    }

    private readonly Lock _lock = new();
    private readonly uint _myTag = BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)) | 1;
    private readonly byte[] _cookie = RandomNumberGenerator.GetBytes(32);
    private readonly SortedDictionary<uint, (byte Flags, ushort Stream, uint Type, byte[] Data)> _waiting = [];
    private readonly MemoryStream _partial = new();
    private readonly LinkedList<Outgoing> _out = new();
    private readonly Dictionary<ushort, ushort> _sequence = [];
    private uint _peerTag, _nextTsn = BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)), _received;
    private ushort _peerPort = 5000;
    private bool _up;
    private long _peerWindow = 100_000, _queued;
    private int _inFlight;
    private double _congestion = 12_000, _slowStartLimit = MaxInFlight, _rtt, _rttSpread, _timeout = 1000;

    public bool Closed { get; private set; }

    /// <summary>Bytes not yet confirmed by the browser.</summary>
    public long Queued { get { lock (_lock) return _queued; } }

    // Sequence numbers wrap around.
    private static bool IsAfter(uint a, uint b) => (int)(a - b) > 0;

    private static uint Checksum(ReadOnlySpan<byte> bytes)
    {
        var c = ~0u;
        foreach (var b in bytes) c = BitOperations.Crc32C(c, b);
        return ~c;
    }

    private static byte[] Chunk(byte type, byte flags, ReadOnlySpan<byte> body)
    {
        var c = new byte[4 + body.Length];
        c[0] = type;
        c[1] = flags;
        BinaryPrimitives.WriteUInt16BigEndian(c.AsSpan(2), (ushort)c.Length);
        body.CopyTo(c.AsSpan(4));
        return c;
    }

    private void SendChunk(byte[] chunk)
    {
        var p = new byte[12 + ((chunk.Length + 3) & ~3)];
        BinaryPrimitives.WriteUInt16BigEndian(p, 5000);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(2), _peerPort);
        BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(4), _peerTag);
        chunk.CopyTo(p, 12);
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(8), Checksum(p));
        sendPacket(p);
    }

    public void Receive(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 16) return;
        var copy = packet.ToArray();
        copy.AsSpan(8, 4).Clear();
        if (Checksum(copy) != BinaryPrimitives.ReadUInt32LittleEndian(packet[8..])) return;

        var complete = new List<(ushort Stream, uint Type, byte[] Data)>();
        lock (_lock)
        {
            var tag = BinaryPrimitives.ReadUInt32BigEndian(packet[4..]);
            var gotData = false;
            for (var at = 12; at + 4 <= packet.Length && !Closed;)
            {
                int length = BinaryPrimitives.ReadUInt16BigEndian(packet[(at + 2)..]);
                if (length < 4 || at + length > packet.Length) break;
                byte type = packet[at], flags = packet[at + 1];
                var body = packet.Slice(at + 4, length - 4);
                at += (length + 3) & ~3;
                if (type != 1 && tag != _myTag) return;
                switch (type)
                {
                    case 0 when _up && body.Length >= 12: // DATA
                        gotData = true;
                        Accept(flags, body, complete);
                        break;
                    case 1 when !_up && body.Length >= 16: // INIT
                        _peerPort = BinaryPrimitives.ReadUInt16BigEndian(packet);
                        AnswerInit(body);
                        break;
                    case 3 when _up && body.Length >= 12: // SACK
                        Confirm(body);
                        break;
                    case 4: // HEARTBEAT
                        SendChunk(Chunk(5, 0, body));
                        break;
                    case 6 or 7: // ABORT, SHUTDOWN
                        Closed = true;
                        break;
                    case 10 when body.SequenceEqual(_cookie): // COOKIE ECHO
                        _up = true;
                        SendChunk(Chunk(11, 0, []));
                        break;
                }
            }
            if (gotData && !Closed) SendSack();
            Pump();
        }

        foreach (var (stream, type, data) in complete)
        {
            if (type != Control) onMessage(stream, data);
            else if (data.Length > 0 && data[0] == 3) Send(stream, Control, [2]); // channel open → acknowledged
        }
    }

    private void AnswerInit(ReadOnlySpan<byte> init)
    {
        _peerTag = BinaryPrimitives.ReadUInt32BigEndian(init);
        _peerWindow = BinaryPrimitives.ReadUInt32BigEndian(init[4..]);
        _received = BinaryPrimitives.ReadUInt32BigEndian(init[12..]) - 1;
        var a = new byte[16 + 4 + _cookie.Length];
        BinaryPrimitives.WriteUInt32BigEndian(a, _myTag);
        BinaryPrimitives.WriteUInt32BigEndian(a.AsSpan(4), Window);
        BinaryPrimitives.WriteUInt16BigEndian(a.AsSpan(8), 1024);
        BinaryPrimitives.WriteUInt16BigEndian(a.AsSpan(10), 1024);
        BinaryPrimitives.WriteUInt32BigEndian(a.AsSpan(12), _nextTsn);
        BinaryPrimitives.WriteUInt16BigEndian(a.AsSpan(16), 7); // state cookie
        BinaryPrimitives.WriteUInt16BigEndian(a.AsSpan(18), (ushort)(4 + _cookie.Length));
        _cookie.CopyTo(a, 20);
        SendChunk(Chunk(2, 0, a));
    }

    private void Accept(byte flags, ReadOnlySpan<byte> body, List<(ushort, uint, byte[])> complete)
    {
        var tsn = BinaryPrimitives.ReadUInt32BigEndian(body);
        if (IsAfter(tsn, _received) && _waiting.Count < 1000)
            _waiting[tsn] = (flags, BinaryPrimitives.ReadUInt16BigEndian(body[4..]), BinaryPrimitives.ReadUInt32BigEndian(body[8..]), body[12..].ToArray());
        while (_waiting.Remove(_received + 1, out var d))
        {
            _received++;
            if ((d.Flags & 2) != 0) _partial.SetLength(0); // first fragment
            if (_partial.Length + d.Data.Length > MaxIncoming) { Closed = true; return; }
            _partial.Write(d.Data);
            if ((d.Flags & 1) != 0) complete.Add((d.Stream, d.Type, _partial.ToArray())); // last fragment
        }
    }

    private void SendSack()
    {
        var gaps = new List<(ushort From, ushort To)>();
        foreach (var tsn in _waiting.Keys.OrderBy(t => t - _received))
        {
            var offset = (ushort)(tsn - _received);
            if (gaps.Count > 0 && gaps[^1].To + 1 == offset) gaps[^1] = (gaps[^1].From, offset);
            else if (gaps.Count < 100) gaps.Add((offset, offset));
        }
        var s = new byte[12 + gaps.Count * 4];
        BinaryPrimitives.WriteUInt32BigEndian(s, _received);
        BinaryPrimitives.WriteUInt32BigEndian(s.AsSpan(4), Window);
        BinaryPrimitives.WriteUInt16BigEndian(s.AsSpan(8), (ushort)gaps.Count);
        for (var i = 0; i < gaps.Count; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(s.AsSpan(12 + i * 4), gaps[i].From);
            BinaryPrimitives.WriteUInt16BigEndian(s.AsSpan(14 + i * 4), gaps[i].To);
        }
        SendChunk(Chunk(3, 0, s));
    }

    private void Confirm(ReadOnlySpan<byte> body)
    {
        var upTo = BinaryPrimitives.ReadUInt32BigEndian(body);
        _peerWindow = BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
        int count = BinaryPrimitives.ReadUInt16BigEndian(body[8..]);
        var gaps = new List<(uint From, uint To)>();
        for (var i = 0; i < count && 16 + i * 4 <= body.Length; i++)
            gaps.Add((upTo + BinaryPrimitives.ReadUInt16BigEndian(body[(12 + i * 4)..]), upTo + BinaryPrimitives.ReadUInt16BigEndian(body[(14 + i * 4)..])));
        var highest = gaps.Count > 0 ? gaps[^1].To : upTo;

        var now = Environment.TickCount64;
        var confirmed = 0;
        var lost = false;
        for (var node = _out.First; node != null;)
        {
            var next = node.Next;
            var m = node.Value;
            if (m.Sends == 0) break;
            var done = !IsAfter(m.Tsn, upTo);
            if (!m.Acked && (done || gaps.Exists(g => !IsAfter(g.From, m.Tsn) && !IsAfter(m.Tsn, g.To))))
            {
                m.Acked = true;
                if (m.InFlight) { m.InFlight = false; _inFlight -= m.Chunk.Length; }
                confirmed += m.Chunk.Length;
                if (m.Sends == 1) Measure(now - m.SentAt);
            }
            if (done) { _out.Remove(node); _queued -= m.Chunk.Length; }
            else if (!m.Acked && m.InFlight && IsAfter(highest, m.Tsn) && ++m.Missing == 3)
            {
                m.InFlight = false;
                _inFlight -= m.Chunk.Length;
                lost = true;
            }
            node = next;
        }
        if (lost) _congestion = _slowStartLimit = Math.Max(_congestion / 2, 4800);
        else if (confirmed > 0) _congestion = Math.Min(MaxInFlight, _congestion + (_congestion < _slowStartLimit ? confirmed : 1200.0 * confirmed / _congestion));
    }

    private void Measure(double ms)
    {
        if (_rtt == 0) { _rtt = ms; _rttSpread = ms / 2; }
        else { _rttSpread += (Math.Abs(_rtt - ms) - _rttSpread) / 4; _rtt += (ms - _rtt) / 8; }
        _timeout = Math.Clamp(_rtt + 4 * _rttSpread + 100, 300, 3000);
    }

    private void Pump()
    {
        if (!_up || Closed) return;
        foreach (var m in _out)
        {
            if (m.Acked || m.InFlight) continue;
            if (_inFlight > 0 && _inFlight + m.Chunk.Length > Math.Min(_congestion, _peerWindow)) break;
            m.InFlight = true;
            m.Missing = 0;
            m.Sends++;
            m.SentAt = Environment.TickCount64;
            _inFlight += m.Chunk.Length;
            SendChunk(m.Chunk);
        }
    }

    /// <summary>Sends again what wasn't confirmed in time. Call this often.</summary>
    public void Tick()
    {
        lock (_lock)
        {
            var now = Environment.TickCount64;
            var lost = false;
            foreach (var m in _out)
            {
                if (m.Sends == 0) break;
                if (!m.InFlight || now - m.SentAt <= _timeout) continue;
                m.InFlight = false;
                _inFlight -= m.Chunk.Length;
                lost = true;
            }
            if (!lost) return;
            _slowStartLimit = Math.Max(_congestion / 2, 4800);
            _congestion = 4800;
            _timeout = Math.Min(_timeout * 2, 3000);
            Pump();
        }
    }

    public void Send(ushort stream, uint type, ReadOnlySpan<byte> data)
    {
        lock (_lock)
        {
            if (Closed) return;
            var number = _sequence.GetValueOrDefault(stream);
            _sequence[stream] = (ushort)(number + 1);
            for (var at = 0; at < data.Length; at += FragmentSize)
            {
                var part = data.Slice(at, Math.Min(FragmentSize, data.Length - at));
                var body = new byte[12 + part.Length];
                BinaryPrimitives.WriteUInt32BigEndian(body, _nextTsn);
                BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(4), stream);
                BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(6), number);
                BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(8), type);
                part.CopyTo(body.AsSpan(12));
                var flags = (byte)((at == 0 ? 2 : 0) | (at + part.Length == data.Length ? 1 : 0));
                var m = new Outgoing { Tsn = _nextTsn++, Chunk = Chunk(0, flags, body) };
                _out.AddLast(m);
                _queued += m.Chunk.Length;
            }
            Pump();
        }
    }
}
