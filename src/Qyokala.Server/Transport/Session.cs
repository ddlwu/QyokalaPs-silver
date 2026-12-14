using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Math.EC.Rfc7748;
using Org.BouncyCastle.Security;
using Qyokala.Server.Protocol;

namespace Qyokala.Server.Transport;

public sealed record SessionKeys(byte[] ClientRxTcp, byte[] ClientTxTcp, byte[] ClientRxUdp, byte[] ClientTxUdp);
public static class SessionCrypto
{
    private static byte[] Blake(byte[] data, int bytes, byte[]? key = null)
    {
        var digest = key == null ? new Blake2bDigest(bytes * 8) : new Blake2bDigest(key, bytes, null, null);
        digest.BlockUpdate(data, 0, data.Length); var output = new byte[bytes]; digest.DoFinal(output, 0); return output;
    }
    public static SessionKeys Derive(byte[] ch, byte[] sh, byte[] shared)
    {
        if (ch.Length != 34 || sh.Length != 48 || shared.Length != 32) throw new ProtocolException("Invalid KDF input lengths");
        var transcript = Blake([.. ch, .. sh], 32); var master = Blake([.. shared, .. ch[2..], .. sh[16..]], 64);
        byte[] Channel(byte[] key, string label) => Blake([.. Encoding.ASCII.GetBytes(label), .. transcript], 32, key);
        return new(Channel(master[..32], "silver-gate-v1/tcp"), Channel(master[32..], "silver-gate-v1/tcp"), Channel(master[..32], "silver-gate-v1/udp"), Channel(master[32..], "silver-gate-v1/udp"));
    }
    public static byte[] Heartbeat()
    {
        // Build 1.0.1.1 decoder RVA 0x4956d00: BE64 Unix ms + BE32 RTT us.
        var body = new byte[12]; BinaryPrimitives.WriteInt64BigEndian(body, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); return body;
    }
    public static byte[] ServerHello(ulong id, int port, byte[] publicKey)
    {
        if (id == 0 || port is < 1 or > 65535 || publicKey.Length != 32) throw new ProtocolException("Invalid ServerHello fields");
        var b = new byte[48]; b[1] = 1; BinaryPrimitives.WriteUInt64BigEndian(b.AsSpan(6), id); BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(14), (ushort)port); publicKey.CopyTo(b, 16); return b;
    }
}
public sealed class CipherState(byte[] key) : IDisposable
{
    private readonly AesGcm aes = new(key, 16);
    private ulong sequence;
    private bool exhausted;
    private byte[] Nonce() { if (exhausted) throw new ProtocolException("Cipher sequence exhausted"); var n = new byte[12]; BinaryPrimitives.WriteUInt64LittleEndian(n, sequence); return n; }
    private void Advance() { if (sequence == ulong.MaxValue) exhausted = true; else sequence++; }
    public byte[] Seal(byte type, byte[] plain)
    {
        if (plain.Length > Wire.MaxBytes - 28) throw new ProtocolException("Encrypted frame exceeds bound");
        var nonce = Nonce(); var wire = new byte[5 + 28 + plain.Length]; wire[0] = type;
        BinaryPrimitives.WriteInt32BigEndian(wire.AsSpan(1), wire.Length - 5); nonce.CopyTo(wire, 5);
        aes.Encrypt(nonce, plain, wire.AsSpan(17, plain.Length), wire.AsSpan(wire.Length - 16), wire.AsSpan(0, 5)); Advance(); return wire;
    }
    public byte[] Open(byte type, byte[] body)
    {
        if (body.Length is < 28 or > Wire.MaxBytes || !CryptographicOperations.FixedTimeEquals(body.AsSpan(0, 12), Nonce())) throw new ProtocolException("Invalid encrypted frame sequence or length");
        var header = new byte[5]; header[0] = type; BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(1), body.Length); var plain = new byte[body.Length - 28];
        try { aes.Decrypt(body.AsSpan(0, 12), body.AsSpan(12, plain.Length), body.AsSpan(body.Length - 16), plain, header); }
        catch (CryptographicException) { throw new ProtocolException("Frame authentication failed"); }
        Advance(); return plain;
    }
    public void Dispose() => aes.Dispose();
}
public static class SessionWireProfile
{
    // Build 1.0.1.1 (Catalog.ClientSha256). Client RVA 0x494C430 reads BE32 status + opaque 16-byte token;
    // OnPktServerHello at RVA 0x494CA30 sends mode 1/2 followed by that token. No process offsets are used here.
    public const int TokenBytes = 16, ClientFinishedBytes = 17, ServerFinishedBytes = 20, ServerTokenOffset = 4;
    public const byte NewSession = 1, ResumeSession = 2;
}
public sealed record ClientFinished(bool Resuming, byte[] Token);
public sealed class GateSession : IDisposable
{
    public ulong Id { get; }
    public byte[] ServerHello { get; }
    public CipherState Receive { get; }
    public CipherState Send { get; }
    public UdpChannel Udp { get; }
    public bool Established { get; private set; }
    private bool finishedRead;
    public GateSession(byte[] ch, ulong id, int port)
    {
        if (ch.Length != 34 || ch[0] != 0 || ch[1] != 1) throw new ProtocolException("ClientHello differs from build 1.0.1.1");
        var sk = new byte[32]; X25519.GeneratePrivateKey(new SecureRandom(), sk); var pk = new byte[32]; X25519.GeneratePublicKey(sk, 0, pk, 0);
        Id = id; ServerHello = SessionCrypto.ServerHello(id, port, pk); var shared = new byte[32];
        try
        {
            if (!X25519.CalculateAgreement(sk, 0, ch, 2, shared, 0)) throw new ProtocolException("Invalid X25519 public key");
            var k = SessionCrypto.Derive(ch, ServerHello, shared); Receive = new(k.ClientTxTcp); Send = new(k.ClientRxTcp); Udp = new(id, k.ClientTxUdp, k.ClientRxUdp);
        }
        finally { CryptographicOperations.ZeroMemory(sk); CryptographicOperations.ZeroMemory(shared); }
    }
    public ClientFinished ReadFinished(byte[] body)
    {
        if (Established || finishedRead) throw new ProtocolException("Duplicate ClientFinished");
        var plain = Receive.Open(3, body);
        if (plain.Length != SessionWireProfile.ClientFinishedBytes || plain[0] is not (SessionWireProfile.NewSession or SessionWireProfile.ResumeSession)) throw new ProtocolException("Unsupported ClientFinished");
        var token = plain[1..]; var resuming = plain[0] == SessionWireProfile.ResumeSession;
        if (!resuming && token.AsSpan().IndexOfAnyExcept((byte)0) >= 0) throw new ProtocolException("New session contains a resume token");
        finishedRead = true; return new(resuming, token);
    }
    public byte[] CompleteFinished(byte[] token)
    {
        if (Established || !finishedRead || token.Length != SessionWireProfile.TokenBytes || token.AsSpan().IndexOfAnyExcept((byte)0) < 0) throw new ProtocolException("Invalid ServerFinished state or token");
        var finished = new byte[SessionWireProfile.ServerFinishedBytes]; token.CopyTo(finished, SessionWireProfile.ServerTokenOffset);
        var wire = Send.Seal(4, finished); Established = true; return wire;
    }
    public byte[] Application(byte type, byte[] body)
    {
        if (!Established || type is not (5 or 6)) throw new ProtocolException("Unexpected handshake state"); var plain = Receive.Open(type, body);
        if (type == 6 && plain.Length != 0) throw new ProtocolException("Unexpected heartbeat payload"); return plain;
    }
    public void Dispose() { Receive.Dispose(); Send.Dispose(); Udp.Dispose(); }
}
public sealed record UdpResult(byte[]? Response, Envelope? Envelope, bool Duplicate, bool OutOfOrder, ulong Sequence, byte PayloadType);
public sealed class UdpChannel(ulong id, byte[] receiveKey, byte[] sendKey) : IDisposable
{
    private readonly AesGcm receive = new(receiveKey, 16), send = new(sendKey, 16);
    private readonly Dictionary<ulong, (byte[] Hash, byte[]? Response)> seen = [];
    private ulong highest, sendSequence;
    private bool received, exhausted;
    public UdpResult Process(byte[] packet, bool acknowledge)
    {
        if (packet.Length is < 37 or > 1232 || BinaryPrimitives.ReadUInt64BigEndian(packet) != id) throw new ProtocolException("UDP bounds or connection mismatch");
        if (packet.AsSpan(16, 4).IndexOfAnyExcept((byte)0) >= 0) throw new ProtocolException("UDP nonce tail differs from build");
        var seq = BinaryPrimitives.ReadUInt64LittleEndian(packet.AsSpan(8)); var hash = SHA256.HashData(packet);
        if (seen.TryGetValue(seq, out var cached))
        {
            if (!CryptographicOperations.FixedTimeEquals(hash, cached.Hash)) throw new ProtocolException("UDP nonce reused with different ciphertext"); return new(cached.Response, null, true, false, seq, 0);
        }
        if (received && highest >= 64 && seq <= highest - 64) throw new ProtocolException("UDP replay window exceeded"); var plain = new byte[packet.Length - 36];
        try { receive.Decrypt(packet.AsSpan(8, 12), packet.AsSpan(20, plain.Length), packet.AsSpan(packet.Length - 16), plain, packet.AsSpan(0, 8)); }
        catch (CryptographicException) { throw new ProtocolException("UDP authentication failed"); }
        Envelope? envelope = null;
        if (plain[0] == 1) envelope = Envelope.Parse(plain[1..]); else if (plain.Length != 17 || plain[0] != 2) throw new ProtocolException("Unsupported UDP plaintext");
        byte[]? response = null;
        if (acknowledge && envelope == null)
        {
            if (exhausted) throw new ProtocolException("UDP send sequence exhausted"); response = new byte[53]; packet.AsSpan(0, 8).CopyTo(response); BinaryPrimitives.WriteUInt64LittleEndian(response.AsSpan(8), sendSequence);
            var ack = new byte[17]; ack[0] = 3; plain.AsSpan(1, 8).CopyTo(ack.AsSpan(1)); BinaryPrimitives.WriteInt64BigEndian(ack.AsSpan(9), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            send.Encrypt(response.AsSpan(8, 12), ack, response.AsSpan(20, 17), response.AsSpan(37), response.AsSpan(0, 8)); if (sendSequence == ulong.MaxValue) exhausted = true; else sendSequence++;
        }
        var outOfOrder = received && seq < highest; highest = received ? Math.Max(highest, seq) : seq; received = true; seen.Add(seq, (hash, response));
        if (highest >= 64) foreach (var old in seen.Keys.Where(n => n <= highest - 64).ToArray()) seen.Remove(old);
        return new(response, envelope, false, outOfOrder, seq, plain[0]);
    }
    public void Dispose() { receive.Dispose(); send.Dispose(); }
}
