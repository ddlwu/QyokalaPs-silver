using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Google.Protobuf.Reflection;
using Org.BouncyCastle.Math.EC.Rfc7748;
using Qyokala.Server;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using Qyokala.Server.Transport;
using static Qyokala.Server.Protocol.Message;
using F = Google.Protobuf.Reflection.FieldDescriptorProto;

var temp = Path.Combine(Path.GetTempPath(), "qyokala-csharp-tests-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
var passed = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); passed++; }
void Reject(Action action, string name)
{
    try { action(); } catch (Exception e) when (e is ProtocolException or ArgumentException or OverflowException) { Check(true, name); return; }
    throw new Exception("FAIL: accepted " + name);
}
var data = Path.Combine(AppContext.BaseDirectory, "data"); var catalog = new Catalog(Path.Combine(data, "protocol")); var content = new Content(data);
var fixture = Message.Json(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures/migration.json")));
byte[] Hex(Message row, string key) => Convert.FromHexString(row.Text(key));
string Canonical(string type, Message message)
{
    var result = new SortedDictionary<string, object>(StringComparer.Ordinal);
    foreach (var f in catalog.Messages[type.TrimStart('.')].Field)
    {
        if (!message.TryGetValue(f.Name, out var v) || f.Name is "timestamp" or "send_time" or "last_msg_time") continue;
        object Normalize(object value) => f.Type == F.Types.Type.Message ? Canonical(f.TypeName, (Message)value) : f.Type == F.Types.Type.Bytes ? Convert.ToHexString((byte[])value) : value;
        if (f.Label == F.Types.Label.Repeated) { var list = message.List(f.Name); if (list.Length != 0) result[f.Name] = list.Select(Normalize).ToArray(); }
        else
        {
            var isDefault = f.Type switch { F.Types.Type.Message => false, F.Types.Type.Bytes => ((byte[])v).Length == 0, F.Types.Type.String => ((string)v).Length == 0, F.Types.Type.Bool => !Convert.ToBoolean(v), _ => Convert.ToDouble(v) == 0 };
            if (!isDefault || f.HasOneofIndex) result[f.Name] = Normalize(v);
        }
    }
    return JsonSerializer.Serialize(result);
}
try
{
    var c = fixture.Child("crypto"); var keys = SessionCrypto.Derive(Hex(c, "client_hello"), Hex(c, "server_hello"), Hex(c, "shared"));
    foreach (var (name, actual) in new[] { ("client_rx_tcp", keys.ClientRxTcp), ("client_tx_tcp", keys.ClientTxTcp), ("client_rx_udp", keys.ClientRxUdp), ("client_tx_udp", keys.ClientTxUdp) }) Check(actual.SequenceEqual(Hex(c, name)), "KDF " + name);
    using (var cipher = new CipherState(keys.ClientRxTcp)) Check(cipher.Seal(5, "qyokala-test"u8.ToArray()).SequenceEqual(Hex(c, "sealed")), "AES-GCM reference bytes");
    using (var send = new CipherState(keys.ClientRxTcp)) using (var receive = new CipherState(keys.ClientRxTcp))
    {
        var sealedFrame = send.Seal(5, [1, 2, 3]); var bad = sealedFrame[5..]; bad[^1] ^= 1;
        Reject(() => receive.Open(5, bad), "GCM tag"); Check(receive.Open(5, sealedFrame[5..]).SequenceEqual(new byte[] { 1, 2, 3 }), "Failed tag does not consume sequence");
        Reject(() => receive.Open(5, sealedFrame[5..]), "TCP replay");
    }
    Reject(() => Envelope.Parse([10, 0, 10, 0]), "Duplicate envelope"); Reject(() => Wire.Read([8, 128]), "Truncated varint"); Reject(() => Wire.Read([0]), "Field zero");
    Reject(() => ServerOptions.ParsePorts("1-65"), "Port count"); Reject(() => ServerOptions.ParsePorts("65536"), "Port range");
    var database = Path.Combine(temp, "parity.sqlite3");
    using (var db = new ProfileStore(database, Path.Combine(data, "schema.sql")))
    {
        var app = new GameApplication(catalog, db, content, fixture.U("connection"), (int)fixture.I("port"));
        foreach (var exchange in fixture.Rows("exchanges"))
        {
            var request = Envelope.Parse(Hex(exchange, "request")); var replies = app.Process(request) ?? throw new Exception("Missing migrated handler: " + exchange.Text("name"));
            var expected = exchange.List("replies").Cast<string>().Select(s => Envelope.Parse(Convert.FromHexString(s))).ToArray();
            Check(replies.Count == expected.Length, exchange.Text("name") + " response count");
            for (var i = 0; i < replies.Count; i++)
            {
                Check(replies[i].Command == expected[i].Command, exchange.Text("name") + " response ID");
                var actual = Canonical(catalog.Type(replies[i].Command), catalog.Decode(replies[i])); var wanted = Canonical(catalog.Type(expected[i].Command), catalog.Decode(expected[i]));
                if (actual != wanted) throw new Exception($"FAIL: {exchange.Text("name")} response {i}\nactual: {actual[..Math.Min(actual.Length, 2000)]}\nexpected: {wanted[..Math.Min(wanted.Length, 2000)]}"); passed++;
            }
        }
        Check(db.Query("SELECT COUNT(*) AS n FROM offline_inventory")[0].I("n") == content.Items.Count, "Give all persisted");
        var before = db.Query("SELECT step FROM offline_quest WHERE role=1337 AND type=1 AND task=10001")[0].I("step");
        _ = new GameApplication(catalog, db, content, 2, 30014); Check(db.Query("SELECT step FROM offline_quest WHERE role=1337 AND type=1 AND task=10001")[0].I("step") == before, "Reconnect keeps quest progress");
        Check(db.Query("PRAGMA foreign_key_check").Length == 0, "Foreign key integrity"); Check(db.Query("PRAGMA quick_check")[0].Text("quick_check") == "ok", "SQLite integrity");
        db.Backup(Path.Combine(temp, "backup.sqlite3"));
        db.Execute("PRAGMA user_version=0"); // The Python save format did not set user_version.
    }
    using (var reopened = new ProfileStore(database, Path.Combine(data, "schema.sql")))
    { Check(reopened.Query("SELECT COUNT(*) AS n FROM offline_inventory")[0].I("n") == content.Items.Count, "Reopen preserves inventory"); Check(reopened.Query("SELECT COUNT(*) AS n FROM qy_character")[0].I("n") == 1, "Reopen keeps male character"); Check(reopened.Query("PRAGMA user_version")[0].I("user_version") == 1, "Version-zero save schema migrated"); }

    using (var boundsDb = new ProfileStore(Path.Combine(temp, "bounds.sqlite3"), Path.Combine(data, "schema.sql")))
    {
        var app = new GameApplication(catalog, boundsDb, content, 1, 30014);
        List<Envelope> Call(string name, Message request)
        {
            var id = catalog.Ids[name]; return app.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), request)))!;
        }
        Call("CS_ACCOUNT_LOGIN", new());
        var module = Of(("module_type", 1), ("sub_version", 1), ("settings", Enumerable.Range(1, 256).Select(i => Of(("key", i), ("value", new byte[4096]))).ToArray()));
        Check(catalog.Decode(Call("CS_REQ_SET_SETTING", Of(("version", 1), ("changes", new[] { module })))[0]).I("result") == 0, "Settings exact aggregate bound");
        var over = Call("CS_REQ_SET_SETTING", Of(("version", 2), ("custom_settings", new[] { Of(("key", 1), ("value", new byte[1]), ("version", 1)) })));
        Check(catalog.Decode(over[0]).I("result") != 0, "Merged settings aggregate rejected");
        Check(boundsDb.Query("SELECT COUNT(*) AS n FROM qy_custom_setting")[0].I("n") == 0 && boundsDb.Query("SELECT version FROM qy_setting_version")[0].I("version") == 1, "Aggregate rejection rolls back version/data");
        var badTeam = Of(("team_id", 1), ("member_data", new[] { Of(("inst_id", 99999), ("character_id", content.Male), ("member_slot_id", 1)) }));
        Check(catalog.Decode(Call("CS_CHARACTER_UPDATE_TEAM", Of(("team_data", badTeam)))[0]).I("result") != 0, "Unowned team rejected");
        boundsDb.Execute("UPDATE qy_character SET level=2"); Check(catalog.Decode(Call("CS_OUTSIDE_ATTRIB_QUERY", new())[0]).I("result") != 0, "Unknown level attributes remain gated");
        var worldId = content.Worlds.Keys.First(); var task = Of(("task_type", 1), ("task_id", 10001));
        Check(catalog.Decode(Call("CS_TASK_TRACK_REQ", Of(("world_map_id", worldId), ("task", task)))[0]).I("result") == 0, "Quest tracking uses world table ID");
        Check(catalog.Decode(Call("CS_TASK_TRACK_DATA_REQ", new())[0]).Rows("tracked").Length == 1, "Quest tracking persisted");
        Check(catalog.Decode(Call("CS_TASK_TRACK_REQ", Of(("world_map_id", content.Profile.I("initial_map_id")), ("task", task)))[0]).I("result") != 0, "Map package ID is not world tracking ID");
        var variable = content.Variables.First(p => content.Tasks.ContainsKey((p.Key.Type, p.Value.I("TaskID"))));
        app.Quests.Begin(variable.Key.Type, variable.Value.I("TaskID"));
        var update = Of(("task_type", variable.Key.Type), ("task_id", variable.Value.I("TaskID")), ("var_id", variable.Key.Id), ("value", 42), ("persist", true));
        Check(catalog.Decode(Call("CS_TASK_LOCAL_VAR_UPDATE_REQ", update)[0]).I("result") == 0, "Declared quest variable accepted");
        Check(boundsDb.Query("SELECT value FROM offline_quest_variable WHERE var=$p0", variable.Key.Id)[0].I("value") == 42, "Quest variable persisted");
        update["var_id"] = uint.MaxValue; Check(catalog.Decode(Call("CS_TASK_LOCAL_VAR_UPDATE_REQ", update)[0]).I("result") != 0, "Undeclared quest variable rejected");
        Reject(() => app.UdpLocation(new(new() { [1] = 1, [2] = (ulong)catalog.Ids["CS_LOCATION_SYNC"] }, [])), "UDP before world entry");
    }

    byte[] UdpPacket(ulong seq, byte[] plain)
    {
        var packet = new byte[36 + plain.Length]; BinaryPrimitives.WriteUInt64BigEndian(packet, 42); BinaryPrimitives.WriteUInt64LittleEndian(packet.AsSpan(8), seq);
        using var aes = new AesGcm(keys.ClientTxUdp, 16); aes.Encrypt(packet.AsSpan(8, 12), plain, packet.AsSpan(20, plain.Length), packet.AsSpan(packet.Length - 16), packet.AsSpan(0, 8)); return packet;
    }
    using (var udp = new UdpChannel(42, keys.ClientTxUdp, keys.ClientRxUdp))
    {
        var request = new byte[17]; request[0] = 2; BinaryPrimitives.WriteUInt64BigEndian(request.AsSpan(1), 1234);
        var packet = UdpPacket(0, request); var result = udp.Process(packet, true); Check(result.Response is { Length: 53 }, "UDP heartbeat reply");
        var plain = new byte[17]; using var aes = new AesGcm(keys.ClientRxUdp, 16); var reply = result.Response!; aes.Decrypt(reply.AsSpan(8, 12), reply.AsSpan(20, 17), reply.AsSpan(37), plain, reply.AsSpan(0, 8));
        Check(plain[0] == 3 && BinaryPrimitives.ReadUInt64BigEndian(plain.AsSpan(1)) == 1234 && Math.Abs(BinaryPrimitives.ReadInt64BigEndian(plain.AsSpan(9)) - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) < 3000, "UDP clock units/direction");
        Check(udp.Process(packet, true).Response!.SequenceEqual(reply), "UDP duplicate cached reply");
        var changed = UdpPacket(0, [2, .. new byte[16]]); Reject(() => udp.Process(changed, true), "UDP nonce reuse");
        udp.Process(UdpPacket(65, request), true); Reject(() => udp.Process(packet, true), "UDP replay window");
    }
    var hb = SessionCrypto.Heartbeat(); Check(hb.Length == 12 && BinaryPrimitives.ReadInt64BigEndian(hb) > 1_000_000_000_000, "TCP clock uses Unix ms");
    var bootstrap = JsonSerializer.Serialize(HttpBootstrap.Response("/query_client_url", 31080, 30014)); Check(bootstrap.Contains("\"ReqResult\":\"OK\"", StringComparison.Ordinal), "HTTP preserves contract case");
    var httpEvents = new System.Collections.Concurrent.ConcurrentQueue<(string Method, string Path, int Status)>();
    await using (var bootstrapServer = HttpBootstrap.Create(0, 30014, (method, path, status) => httpEvents.Enqueue((method, path, status))))
    {
        await bootstrapServer.StartAsync();
        using var httpClient = new HttpClient { BaseAddress = new Uri(bootstrapServer.Urls.Single()), Timeout = TimeSpan.FromSeconds(5) };
        using var urls = JsonDocument.Parse(await httpClient.GetStringAsync("/1.0/Release/query_client_url?local_probe=do-not-log-query"));
        Check(urls.RootElement.GetProperty("ReqResult").GetString() == "OK", "Native version-prefixed HTTP bootstrap contract");
        using var info = JsonDocument.Parse(await httpClient.GetStringAsync("/1.0/Release/server_info"));
        Check(info.RootElement.GetProperty("server_info")[0].GetProperty("addr").GetProperty("port").GetInt32() == 30014, "Native version-prefixed server info gate");
        using var missing = await httpClient.GetAsync("/1.0/Release/query_quality_device");
        Check(missing.StatusCode == HttpStatusCode.NotFound, "Unknown native optional route remains explicit");
        await bootstrapServer.StopAsync();
        Check(httpEvents.Count == 3 && httpEvents.First() == ("GET", "/1.0/Release/query_client_url", 200), "HTTP diagnostics omit query data and record response status");
    }

    using var networkDb = new ProfileStore(Path.Combine(temp, "network.sqlite3"), Path.Combine(data, "schema.sql")); using var eventLog = new EventLog(Path.Combine(temp, "gate.jsonl")); using var stop = new CancellationTokenSource(); using var capacity = new SemaphoreSlim(16);
    await using (var gate = new Gate(0, catalog, content, networkDb, eventLog, capacity, true, stop.Token))
    {
        gate.Start(); using var client = new TcpClient(); await client.ConnectAsync(IPAddress.Loopback, gate.Port); var stream = client.GetStream();
        async Task<(byte Type, byte[] Body)> Receive()
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5)); var header = new byte[5]; await stream.ReadExactlyAsync(header, deadline.Token); var size = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1)); Check(size is >= 0 and <= Wire.MaxBytes, "Network frame bound"); var body = new byte[size]; await stream.ReadExactlyAsync(body, deadline.Token); return (header[0], body);
        }
        var privateKey = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray(); var pub = new byte[32]; X25519.GeneratePublicKey(privateKey, 0, pub, 0); var ch = new byte[] { 0, 1 }.Concat(pub).ToArray();
        await stream.WriteAsync(Wire.Frame(1, ch)); var hello = await Receive(); Check(hello.Type == 2 && hello.Body.Length == 48, "Real socket ServerHello");
        var shared = new byte[32]; Check(X25519.CalculateAgreement(privateKey, 0, hello.Body, 16, shared, 0), "Socket X25519 agreement"); var k = SessionCrypto.Derive(ch, hello.Body, shared);
        using var tx = new CipherState(k.ClientTxTcp); using var rx = new CipherState(k.ClientRxTcp);
        await stream.WriteAsync(tx.Seal(3, [1, .. new byte[16]])); var finished = await Receive(); Check(finished.Type == 4 && rx.Open(4, finished.Body).Length == 20, "Real socket ServerFinished");
        async Task<Envelope> Exchange(string name, Message request)
        {
            var env = new Envelope(new() { [1] = 1, [2] = (ulong)catalog.Ids[name] }, catalog.Encode(catalog.Type(catalog.Ids[name]), request)); await stream.WriteAsync(tx.Seal(5, env.Encode())); var response = await Receive(); return Envelope.Parse(rx.Open(response.Type, response.Body));
        }
        var login = await Exchange("CS_ACCOUNT_LOGIN", new()); Check(catalog.Decode(login).Child("brief_role").I("role_id") == 1337, "Socket account login");
        var roleReply = await Exchange("CS_ROLE_LOGIN", Of(("role_id", 1337))); var map = catalog.Decode(roleReply).I("map_id"); Check(map == content.Profile.I("initial_map_id"), "Socket new role story map");
        var mapReady = await Exchange("CS_ENTER_MAP", Of(("role_id", 1337), ("map_id", map))); Check(mapReady.Command == catalog.Ids["SC_MAP_READY_NTF"], "Socket map ready order"); var entered = await Receive(); Check(Envelope.Parse(rx.Open(entered.Type, entered.Body)).Command == catalog.Ids["SC_ENTER_MAP"], "Socket enter map");
        var world = await Exchange("CS_FIN_ENTER_MAP", Of(("role_id", 1337), ("map_id", map))); Check(world.Command == catalog.Ids["SC_FIN_ENTER_MAP"], "Socket world finish"); var notification = await Receive(); Check(Envelope.Parse(rx.Open(notification.Type, notification.Body)).Command == catalog.Ids["SC_NTF_TASK_PROGRESS_UPDATE"], "Socket arrival quest notification");
        await stream.WriteAsync(tx.Seal(6, [])); var clock = await Receive(); Check(clock.Type == 6 && rx.Open(6, clock.Body).Length == 12, "Socket heartbeat");
        using var clientUdp = new UdpClient(); clientUdp.Connect(IPAddress.Loopback, gate.Port); var connectionId = BinaryPrimitives.ReadUInt64BigEndian(hello.Body.AsSpan(6));
        var location = new Envelope(new() { [1] = 1, [2] = (ulong)catalog.Ids["CS_LOCATION_SYNC"] }, catalog.Encode(catalog.Type(catalog.Ids["CS_LOCATION_SYNC"]), Of(("map_id", map), ("location", Of(("x", 100), ("y", -200), ("z", 300))))));
        async Task SendLocation(Envelope envelope, ulong sequence)
        {
            var udpPlain = new byte[] { 1 }.Concat(envelope.Encode()).ToArray(); var udpPacket = new byte[36 + udpPlain.Length]; BinaryPrimitives.WriteUInt64BigEndian(udpPacket, connectionId); BinaryPrimitives.WriteUInt64LittleEndian(udpPacket.AsSpan(8), sequence);
            using (var aes = new AesGcm(k.ClientTxUdp, 16)) aes.Encrypt(udpPacket.AsSpan(8, 12), udpPlain, udpPacket.AsSpan(20, udpPlain.Length), udpPacket.AsSpan(udpPacket.Length - 16), udpPacket.AsSpan(0, 8));
            await clientUdp.SendAsync(udpPacket);
        }
        var invalidLocation = new Envelope(location.Header, catalog.Encode(catalog.Type(location.Command), Of(("map_id", ulong.MaxValue), ("location", Of(("x", 0), ("y", 0), ("z", 0))))));
        await SendLocation(invalidLocation, 0);
        await SendLocation(location, 1);
        var synced = false;
        for (var i = 0; i < 50 && !synced; i++) { await Task.Delay(20); lock (networkDb.Sync) synced = networkDb.Query("SELECT x FROM offline_position WHERE role=1337").FirstOrDefault()?.I("x") == 100; }
        Check(synced, "Real authenticated UDP position persisted after malformed application packet"); client.Close();
    }
    Console.WriteLine($"PASS: {passed} assertions; 117 reference exchanges; encrypted TCP/UDP and SQLite tested.");
}
finally
{
    // Every test-owned SQLite/socket handle is disposed before removing this exact temporary root.
    try { Directory.Delete(temp, true); } catch (IOException) { Console.WriteLine("Test diagnostics kept: " + temp); }
}
