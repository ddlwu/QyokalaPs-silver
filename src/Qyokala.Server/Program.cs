using System.Text.Json;
using Qyokala.Server;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using Qyokala.Server.Transport;
using static Qyokala.Server.Protocol.Message;

try
{
    if (args.FirstOrDefault() == "db") { DatabaseCommands.Run(args[1..]); return; }
    if (args.FirstOrDefault() == "content") { ContentCommands.Run(args[1..]); return; }
    var options = ServerOptions.Parse(args);
    if (options.Check)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) }; var json = await client.GetStringAsync($"http://127.0.0.1:{options.HttpPort}/query_client_url");
        using var result = JsonDocument.Parse(json); if (result.RootElement.GetProperty("ReqResult").GetString() != "OK") throw new ProtocolException("Unexpected bootstrap response");
        Console.WriteLine("HTTP ready; gameplay is not verified by this check."); return;
    }
    var catalog = new Catalog(Path.Combine(options.Data, "protocol")); var content = new Content(options.Data, options.GachaRules);
    if (content.Gacha.Pools.Count != 0) Console.WriteLine("Revelation: operator-configured PRIVATE-SERVER rules are active. These are not official probabilities. Use /gacha rules in bot chat; --no-gacha disables draws.");
    Directory.CreateDirectory(Path.GetDirectoryName(options.Database)!);
    using var databaseLock = new FileStream(options.Database + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    using var log = new EventLog(options.Log); using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    if (options.StopAfter != null) stop.CancelAfter(TimeSpan.FromSeconds(options.StopAfter.Value));
    using var db = new ProfileStore(options.Database, Path.Combine(options.Data, "schema.sql"));
    using var capacity = new SemaphoreSlim(16); var gates = new List<Gate>(); await using var http = HttpBootstrap.Create(options.HttpPort, options.GatePort,
        (method, path, status) => log.Write("HTTP_REPLIED", Of(("method", method), ("path", path), ("status", status))),
        () => { lock (db.Sync) return new Gacha(catalog, db, content, new Economy(catalog, db, content, GameApplication.Role), GameApplication.Role).History(); });
    using var resumptions = new TransportSessions();
    try
    {
        foreach (var port in options.Ports)
        {
            var gate = new Gate(port, catalog, content, db, log, capacity, options.UdpAck, stop.Token, resumptions); gates.Add(gate); gate.Start();
        }
        await http.StartAsync(stop.Token); log.Write("SERVER_READY", Of(("backend", "csharp"), ("database", options.Database), ("gate", options.GatePort), ("http", options.HttpPort), ("client_sha256", Catalog.ClientSha256), ("schema_version", ProfileStore.SchemaVersion), ("gacha_configured_pools", content.Gacha.Pools.Count), ("gacha_rules_sha256", content.Gacha.RulesSha256 ?? "none")));
        Console.WriteLine($"QyokalaPs-silver C#\nSQLite: {options.Database}\nLog: {options.Log}\nPress Ctrl+C to stop.");
        try { await Task.Delay(Timeout.Infinite, stop.Token); } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }
    finally
    {
        await stop.CancelAsync(); await http.StopAsync(); foreach (var gate in gates) await gate.DisposeAsync(); log.Write("SERVER_STOPPED");
    }
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or ProtocolException or InvalidOperationException or System.Net.Sockets.SocketException or Microsoft.Data.Sqlite.SqliteException)
{ Console.Error.WriteLine(e.Message); Environment.ExitCode = 1; }
