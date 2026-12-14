using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Org.BouncyCastle.Math.EC.Rfc7748;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using Qyokala.Server.Transport;
using static Qyokala.Server.Protocol.Message;

internal static class ReconnectChecks
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class Peer(TcpClient socket, CipherState tx, CipherState rx, byte[] udpKey, ulong connection) : IDisposable
    {
        public TcpClient Socket { get; } = socket;
        public byte[] Token { get; private set; } = [];
        public async Task<(byte Type, byte[] Body)> Read()
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var stream = Socket.GetStream(); var header = new byte[5]; await stream.ReadExactlyAsync(header, deadline.Token);
            var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1));
            if (length is < 0 or > Wire.MaxBytes) throw new ProtocolException("Probe frame exceeds bound");
            var body = new byte[length]; await stream.ReadExactlyAsync(body, deadline.Token); return (header[0], body);
        }
        public async Task Finish(byte mode, byte[] token)
        {
            await Socket.GetStream().WriteAsync(tx.Seal(3, [mode, .. token]));
            var frame = await Read(); if (frame.Type != 4) throw new ProtocolException("Probe expected ServerFinished");
            var plain = rx.Open(4, frame.Body);
            if (plain.Length != SessionWireProfile.ServerFinishedBytes || BinaryPrimitives.ReadInt32BigEndian(plain) != 0) throw new ProtocolException("Probe handshake did not succeed");
            Token = plain[SessionWireProfile.ServerTokenOffset..];
        }
        public async Task<Envelope> Exchange(Catalog catalog, string name, Message request)
        {
            var id = catalog.Ids[name]; var envelope = new Envelope(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), request));
            await Socket.GetStream().WriteAsync(tx.Seal(5, envelope.Encode()));
            var response = name switch { "CS_CHARACTER_CUR_TEAM_REQ" => "SC_CHARACTER_CUR_TEAM_RSP", "CS_REQ_READ_GUIDE" => "SC_RES_READ_GUIDE", "CS_REQ_ABYSS_INFO" => "SC_RES_ABYSS_INFO", "CS_ACTIVITY_LIST_REQ" => "SC_ACTIVITY_LIST_RES", "CS_Get_Pool_Info_Req" => "SC_Get_Pool_Info_Ack", _ => name.Replace("CS_", "SC_", StringComparison.Ordinal) };
            return await Until(catalog.Ids[response]);
        }
        public async Task<Envelope> Until(int command)
        {
            for (var i = 0; i < 64; i++)
            {
                var frame = await Read(); var message = Envelope.Parse(rx.Open(frame.Type, frame.Body)); if (message.Command == command) return message;
            }
            throw new ProtocolException("Probe notification queue exceeded bound");
        }
        public async Task Location(int port, Catalog catalog, long map)
        {
            var id = catalog.Ids["CS_LOCATION_SYNC"];
            var envelope = new Envelope(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), Of(("map_id", map), ("location", Of(("x", 12345), ("y", 23456), ("z", 34567))))));
            var plain = new byte[] { 1 }.Concat(envelope.Encode()).ToArray(); var packet = new byte[36 + plain.Length];
            BinaryPrimitives.WriteUInt64BigEndian(packet, connection);
            using (var aes = new AesGcm(udpKey, 16)) aes.Encrypt(packet.AsSpan(8, 12), plain, packet.AsSpan(20, plain.Length), packet.AsSpan(packet.Length - 16), packet.AsSpan(0, 8));
            using var udp = new UdpClient(); await udp.SendAsync(packet, new IPEndPoint(IPAddress.Loopback, port));
        }
        public void Dispose() { Socket.Dispose(); tx.Dispose(); rx.Dispose(); CryptographicOperations.ZeroMemory(udpKey); CryptographicOperations.ZeroMemory(Token); }
    }
    private static async Task<Peer> Connect(int port)
    {
        var socket = new TcpClient();
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback, port);
            var secret = RandomNumberGenerator.GetBytes(32); var pub = new byte[32]; X25519.GeneratePublicKey(secret, 0, pub, 0);
            var hello = new byte[] { 0, 1 }.Concat(pub).ToArray(); await socket.GetStream().WriteAsync(Wire.Frame(1, hello));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var header = new byte[5]; await socket.GetStream().ReadExactlyAsync(header, deadline.Token);
            if (header[0] != 2 || BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1)) != 48) throw new ProtocolException("Probe ServerHello differs");
            var server = new byte[48]; await socket.GetStream().ReadExactlyAsync(server, deadline.Token); var shared = new byte[32];
            if (!X25519.CalculateAgreement(secret, 0, server, 16, shared, 0)) throw new ProtocolException("Probe key agreement failed");
            var keys = SessionCrypto.Derive(hello, server, shared); CryptographicOperations.ZeroMemory(secret); CryptographicOperations.ZeroMemory(shared);
            var peer = new Peer(socket, new(keys.ClientTxTcp), new(keys.ClientRxTcp), keys.ClientTxUdp.ToArray(), BinaryPrimitives.ReadUInt64BigEndian(server.AsSpan(6)));
            foreach (var key in new[] { keys.ClientTxTcp, keys.ClientRxTcp, keys.ClientTxUdp, keys.ClientRxUdp }) CryptographicOperations.ZeroMemory(key);
            return peer;
        }
        catch { socket.Dispose(); throw; }
    }
    public static async Task Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        using var db = new ProfileStore(Path.Combine(temp, "reconnect.sqlite3"), Path.Combine(data, "schema.sql"));
        var clock = new Clock();
        using (var store = new TransportSessions(clock, TimeSpan.FromSeconds(30), 1))
        {
            using var socket1 = new TcpClient(); var created = 0;
            GameApplication Create() { created++; return new(catalog, db, content, 10, 32014); }
            var first = store.Open(new(false, new byte[16]), socket1, 10, Create);
            var token = first.Token.ToArray();
            check(token.Length == 16 && token.Any(b => b != 0), "New sessions receive a random 128-bit opaque resume token");
            using var socket2 = new TcpClient(); var fullRejected = false;
            try { store.Open(new(false, new byte[16]), socket2, 11, Create); } catch (ProtocolException) { fullRejected = true; }
            check(fullRejected, "Resumable application retention has an enforced capacity bound");
            clock.Now += TimeSpan.FromMinutes(5);
            var second = store.Open(new(true, token), socket2, 11, Create); store.Detach(first);
            check(created == 1 && ReferenceEquals(first.Slot.App, second.Slot.App) && second.IsCurrent && !first.IsCurrent, "Active reconnect transfers the existing application and stale cleanup cannot detach its replacement");
            store.Detach(second); clock.Now += TimeSpan.FromSeconds(31); var expiredRejected = false;
            using var socket3 = new TcpClient();
            try { store.Open(new(true, token), socket3, 12, Create); } catch (ProtocolException) { expiredRejected = true; }
            check(expiredRejected && created == 1, "Expired resume tokens are rejected without creating an unauthenticated application");
            CryptographicOperations.ZeroMemory(token); CryptographicOperations.ZeroMemory(first.Token); CryptographicOperations.ZeroMemory(second.Token);
        }
        using var sessions = new TransportSessions(); using var log = new EventLog(Path.Combine(temp, "reconnect.jsonl")); using var capacity = new SemaphoreSlim(16); using var stop = new CancellationTokenSource();
        var localContent = new Content(data, Path.Combine(data, "gacha-private-defaults.json"));
        await using var gate = new Gate(0, catalog, localContent, db, log, capacity, true, stop.Token, sessions);
        await using var otherGate = new Gate(0, catalog, localContent, db, log, capacity, true, stop.Token, sessions);
        gate.Start(); otherGate.Start();
        using var original = await Connect(gate.Port); await original.Finish(1, new byte[16]);
        check(catalog.Decode(await original.Exchange(catalog, "CS_ACCOUNT_LOGIN", new())).I("result") == 0, "Reconnect fixture starts with authenticated account login");
        var role = catalog.Decode(await original.Exchange(catalog, "CS_ROLE_LOGIN", Of(("role_id", GameApplication.Role)))); var map = role.I("map_id");
        await original.Exchange(catalog, "CS_ENTER_MAP", Of(("role_id", GameApplication.Role), ("map_id", map)));
        await original.Exchange(catalog, "CS_FIN_ENTER_MAP", Of(("role_id", GameApplication.Role), ("map_id", map)));
        using var resumed = await Connect(otherGate.Port); await resumed.Finish(2, original.Token);
        check(resumed.Token.SequenceEqual(original.Token), "Validated resume returns the same opaque token so a lost handshake reply can be retried");
        check(catalog.Decode(await resumed.Exchange(catalog, "CS_CHARACTER_CUR_TEAM_REQ", new())).I("result") == 0, "Encrypted cross-gate reconnect accepts gameplay immediately without replaying account/role login");
        var oldClosed = false;
        try { for (var i = 0; i < 16; i++) await original.Read(); } catch (Exception e) when (e is EndOfStreamException or IOException or SocketException) { oldClosed = true; }
        check(oldClosed, "A resumed transport closes the superseded socket");
        var guideId = content.GraphicGuides.Guides.Values.First(r => r.I("unlockCondition") == 0).I("ID");
        check(catalog.Decode(await resumed.Exchange(catalog, "CS_REQ_READ_GUIDE", Of(("guide_id", new[] { guideId })))).I("result") == 0, "The exact tutorial-read request that previously disconnected now succeeds over a resumed encrypted session");
        var abyssReply = await resumed.Exchange(catalog, "CS_REQ_ABYSS_INFO", new());
        check(abyssReply.Command == 22101 && catalog.Decode(abyssReply).I("result") == 0 && catalog.Decode(abyssReply).Child("abyss_data").Rows("abyss_list").Length == 3, "The stalled Abyss request now receives a native unplayed snapshot through real encrypted TCP");
        check(catalog.Decode(await resumed.Exchange(catalog, "CS_ACTIVITY_LIST_REQ", new())).Child("activity_list").Rows("activity_infos").Length == 15, "City Events returns authored activity entries over the resumed encrypted transport");
        var pools = catalog.Decode(await resumed.Exchange(catalog, "CS_Get_Pool_Info_Req", new())).Rows("pool_info");
        check(pools.Length == 7 && pools.All(p => p.I("ret") == 0), "Revelation returns seven configured local banners over real encrypted TCP");
        check(catalog.Decode(await resumed.Exchange(catalog, "CS_CHARACTER_CUR_TEAM_REQ", new())).I("result") == 0, "Encrypted gameplay traffic continues after the three menu queries");
        await resumed.Location(otherGate.Port, catalog, map); var synced = false;
        for (var i = 0; i < 50 && !synced; i++) { await Task.Delay(20); lock (db.Sync) synced = db.Query("SELECT x FROM offline_position WHERE role=$p0 AND map=$p1", GameApplication.Role, map).FirstOrDefault()?.I("x") == 12345; }
        check(synced, "Resumed session keeps entered-world state and accepts the new authenticated UDP channel at sequence zero");
        var wrong = resumed.Token.ToArray(); wrong[0] ^= 1;
        using (var invalid = await Connect(gate.Port))
        {
            var rejected = false;
            try { await invalid.Finish(2, wrong); } catch (Exception e) when (e is EndOfStreamException or IOException or SocketException) { rejected = true; }
            check(rejected, "An unknown resume token is rejected after authenticated key exchange");
        }
        using (var invalid = await Connect(gate.Port))
        {
            var rejected = false;
            try { await invalid.Finish(1, resumed.Token); } catch (Exception e) when (e is EndOfStreamException or IOException or SocketException) { rejected = true; }
            check(rejected, "Fresh-session mode cannot smuggle a resume token");
        }
        check(catalog.Decode(await resumed.Exchange(catalog, "CS_CHARACTER_CUR_TEAM_REQ", new())).I("result") == 0, "Invalid resume attempts leave the legitimate active session usable");
        var retryToken = resumed.Token.ToArray(); resumed.Socket.Close();
        using var retried = await Connect(gate.Port); await retried.Finish(2, retryToken);
        check(catalog.Decode(await retried.Exchange(catalog, "CS_CHARACTER_CUR_TEAM_REQ", new())).I("result") == 0, "A disconnected session can resume again on a fresh TCP cipher without reinitializing its application");
        CryptographicOperations.ZeroMemory(wrong); CryptographicOperations.ZeroMemory(retryToken);
    }
}
