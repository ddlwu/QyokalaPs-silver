using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Transport;

public sealed class EventLog : IDisposable
{
    private readonly StreamWriter stream;
    private readonly object sync = new();
    public EventLog(string path) { Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!); stream = new(path, true, new System.Text.UTF8Encoding(false)) { AutoFlush = true }; }
    public void Write(string kind, Message? fields = null)
    {
        var row = fields?.Copy() ?? new Message(); row["kind"] = kind; row["utc"] = DateTimeOffset.UtcNow.ToString("O");
        lock (sync) stream.WriteLine(System.Text.Json.JsonSerializer.Serialize(row));
        if (kind is "SERVER_READY" or "APPLICATION_INTERNAL_ERROR" or "SERVER_STOPPED") Console.WriteLine(kind);
    }
    public void Dispose() { lock (sync) stream.Dispose(); }
}
public sealed class Gate : IAsyncDisposable
{
    private const int MapReadyDispatchDelayMs = 50; // Loopback scheduling policy, not an official game timing constant.
    private readonly TcpListener listener;
    private readonly UdpClient udp;
    private readonly CancellationTokenSource stopping;
    private readonly Catalog catalog;
    private readonly Content content;
    private readonly ProfileStore db;
    private readonly EventLog log;
    private readonly SemaphoreSlim capacity;
    private readonly bool acknowledgeUdp;
    private readonly TransportSessions resumptions;
    private readonly bool ownsResumptions;
    private readonly ConcurrentDictionary<ulong, ClientContext> clients = new();
    private readonly ConcurrentDictionary<int, Task> tasks = new();
    private Task? acceptTask, udpTask;
    private int taskId;
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
    private sealed class ClientContext(TcpClient socket, GateSession session, TransportSessions.Lease lease)
    {
        public readonly TcpClient Socket = socket;
        public readonly GateSession Session = session;
        public object Sync => lease.Slot.Sync;
        public GameApplication App => lease.Slot.App;
        public bool Current => lease.IsCurrent;
        public bool UdpReported, PositionReported, Closed;
        public long RejectedApplicationPackets;
    }
    public Gate(int port, Catalog catalog, Content content, ProfileStore db, EventLog log, SemaphoreSlim capacity, bool acknowledgeUdp, CancellationToken stop, TransportSessions? resumptions = null)
    {
        this.catalog = catalog; this.content = content; this.db = db; this.log = log; this.capacity = capacity; this.acknowledgeUdp = acknowledgeUdp;
        ownsResumptions = resumptions == null; this.resumptions = resumptions ?? new();
        stopping = CancellationTokenSource.CreateLinkedTokenSource(stop); listener = new(IPAddress.Loopback, port); udp = new(AddressFamily.InterNetwork);
    }
    public void Start()
    {
        listener.Start(16);
        try { udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, Port)); }
        catch { listener.Stop(); udp.Dispose(); throw; }
        acceptTask = Accept(); udpTask = UdpLoop(); log.Write("OFFLINE_LISTEN", Of(("tcp", Port), ("udp", Port), ("backend", "csharp"), ("client_sha256", Catalog.ClientSha256)));
    }
    private async Task Accept()
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                var socket = await listener.AcceptTcpClientAsync(stopping.Token);
                if (!capacity.Wait(0)) { socket.Dispose(); continue; }
                socket.NoDelay = true; var id = Interlocked.Increment(ref taskId); var task = Client(socket); tasks[id] = task;
                _ = task.ContinueWith(completed => { tasks.TryRemove(id, out var ignored); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (SocketException) when (stopping.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (stopping.IsCancellationRequested) { }
    }
    private async Task<(byte Kind, byte[] Body)> Read(NetworkStream stream)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token); deadline.CancelAfter(TimeSpan.FromSeconds(45));
        var header = new byte[5]; await stream.ReadExactlyAsync(header, deadline.Token); var size = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(1));
        if (size > Wire.MaxBytes) throw new ProtocolException("Frame exceeds size limit"); var body = new byte[(int)size]; await stream.ReadExactlyAsync(body, deadline.Token); return (header[0], body);
    }
    private async Task Write(NetworkStream stream, byte[] bytes)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token); deadline.CancelAfter(TimeSpan.FromSeconds(45)); await stream.WriteAsync(bytes, deadline.Token);
    }
    private async Task Client(TcpClient socket)
    {
        GateSession? session = null; ClientContext? context = null; TransportSessions.Lease? lease = null; ulong id = 0;
        try
        {
            var stream = socket.GetStream(); var (kind, body) = await Read(stream); if (kind != 1) throw new ProtocolException("Expected ClientHello");
            do { id = BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(8)); } while (id == 0 || clients.ContainsKey(id));
            session = new(body, id, Port);
            await Write(stream, Wire.Frame(2, session.ServerHello)); (kind, body) = await Read(stream); if (kind != 3) throw new ProtocolException("Expected ClientFinished");
            var finished = session.ReadFinished(body);
            try { lease = resumptions.Open(finished, socket, id, () => new(catalog, db, content, id, Port, log.Write)); }
            finally { CryptographicOperations.ZeroMemory(finished.Token); }
            context = new(socket, session, lease);
            if (!clients.TryAdd(id, context)) throw new ProtocolException("Connection ID collision");
            await Write(stream, session.CompleteFinished(lease.Token));
            CryptographicOperations.ZeroMemory(lease.Token);
            log.Write(lease.Resumed ? "TRANSPORT_RESUMED" : "TRANSPORT_ESTABLISHED", Of(("conn_id", id), ("previous_conn_id", lease.PreviousConnection)));
            var timeReported = false; var slowRequests = 0;
            while (!stopping.IsCancellationRequested)
            {
                (kind, body) = await Read(stream); var plain = session.Application(kind, body);
                if (kind == 6)
                {
                    var ack = SessionCrypto.Heartbeat(); await Write(stream, session.Send.Seal(6, ack));
                    if (!timeReported) { timeReported = true; log.Write("TIME_SYNC_SENT", Of(("conn_id", id), ("server_unix_ms", BinaryPrimitives.ReadInt64BigEndian(ack)))); } continue;
                }
                var envelope = Envelope.Parse(plain); var summary = catalog.Summary(envelope); summary["conn_id"] = id; log.Write("APPLICATION_SCHEMA", summary);
                var gameplay = GameplayDiagnostics.Request(catalog, envelope);
                if (gameplay != null) { gameplay["conn_id"] = id; log.Write("APPLICATION_GAMEPLAY_REQUEST", gameplay); }
                List<Envelope>? replies;
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                lock (context.Sync) { if (!context.Current) break; replies = context.App.Process(envelope); }
                var duration = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (duration >= 1000 && (++slowRequests <= 5 || slowRequests % 32 == 0))
                    log.Write("APPLICATION_SLOW", Of(("conn_id", id), ("command_name", catalog.Commands[envelope.Command].Name), ("duration_ms", (long)duration), ("slow_request_count", slowRequests)));
                if (replies == null) { log.Write("APPLICATION_INCOMPLETE", summary); continue; }
                var previousReply = 0;
                foreach (var reply in replies)
                {
                    // Local transport policy: let the client finish registering its
                    // travel callbacks before delivering the independent ready event.
                    if (previousReply == catalog.Ids["SC_ENTER_MAP"] && reply.Command == catalog.Ids["SC_MAP_READY_NTF"])
                        await Task.Delay(MapReadyDispatchDelayMs, stopping.Token);
                    await Write(stream, session.Send.Seal(5, reply.Encode())); var meta = catalog.Summary(reply); meta["conn_id"] = id; log.Write("APPLICATION_REPLIED", meta);
                    if (GameplayDiagnostics.Reply(catalog, reply) is { } economyReply) { economyReply["conn_id"] = id; log.Write("APPLICATION_ECONOMY_REPLY", economyReply); }
                    previousReply = reply.Command;
                }
            }
        }
        catch (EndOfStreamException) { log.Write("TCP_CLOSED", Of(("conn_id", id))); }
        catch (OperationCanceledException) { if (!stopping.IsCancellationRequested) log.Write("TCP_REJECTED", Of(("conn_id", id), ("reason", "Frame deadline exceeded"))); }
        catch (Exception e) when (e is ProtocolException or IOException or SocketException or ArgumentException or OverflowException)
        { if (!stopping.IsCancellationRequested) log.Write("TCP_REJECTED", Of(("conn_id", id), ("error_type", e.GetType().Name), ("reason", e.Message))); }
        catch (Exception e) { log.Write("APPLICATION_INTERNAL_ERROR", Of(("conn_id", id), ("error_type", e.GetType().Name), ("stack", e.ToString()))); }
        finally
        {
            clients.TryRemove(id, out _); if (context != null) lock (context.Sync) { context.Closed = true; session?.Dispose(); } else session?.Dispose(); socket.Dispose(); capacity.Release();
            if (lease != null) { CryptographicOperations.ZeroMemory(lease.Token); resumptions.Detach(lease); }
        }
    }
    private async Task UdpLoop()
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                var packet = await udp.ReceiveAsync(stopping.Token);
                if (packet.Buffer.Length is < 37 or > 1232 || !clients.TryGetValue(BinaryPrimitives.ReadUInt64BigEndian(packet.Buffer), out var c)) continue;
                try
                {
                    UdpResult result;
                    lock (c.Sync)
                    {
                        if (c.Closed || !c.Current || !c.Session.Established) continue;
                        result = c.Session.Udp.Process(packet.Buffer, acknowledgeUdp);
                        if (!result.Duplicate && result.Envelope != null && !result.OutOfOrder && result.Envelope.Command == catalog.Ids["CS_LOCATION_SYNC"])
                        {
                            var persisted = c.App.UdpLocation(result.Envelope);
                            if (persisted && !c.PositionReported) { c.PositionReported = true; log.Write("UDP_LOCATION_PERSISTED", Of(("conn_id", c.Session.Id), ("map_id", c.App.Position.CurrentMap!.Value), ("sequence", result.Sequence))); }
                        }
                        if (!c.UdpReported && result.PayloadType == 2)
                        { c.UdpReported = true; log.Write("UDP_LAYOUT_VERIFIED", Of(("conn_id", c.Session.Id), ("sequence", result.Sequence))); }
                    }
                    if (result.Response != null) await udp.SendAsync(result.Response, packet.RemoteEndPoint, stopping.Token);
                }
                catch (Exception e) when (e is ProtocolException or ArgumentException or OverflowException)
                {
                    lock (c.Sync)
                    {
                        c.RejectedApplicationPackets++;
                        if (c.RejectedApplicationPackets <= 3 || c.RejectedApplicationPackets % 128 == 0)
                            log.Write("UDP_APPLICATION_REJECTED", Of(("conn_id", c.Session.Id), ("map_id", c.App.Position.CurrentMap ?? 0),
                                ("rejected_count", c.RejectedApplicationPackets), ("error_type", e.GetType().Name), ("reason", e.Message)));
                    }
                }
                catch (Exception e)
                {
                    log.Write("APPLICATION_INTERNAL_ERROR", Of(("conn_id", c.Session.Id), ("transport", "udp"), ("error_type", e.GetType().Name), ("stack", e.ToString())));
                    c.Socket.Dispose();
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (stopping.IsCancellationRequested) { }
        catch (SocketException) when (stopping.IsCancellationRequested) { }
    }
    public async ValueTask DisposeAsync()
    {
        await stopping.CancelAsync(); listener.Stop(); udp.Dispose();
        foreach (var c in clients.Values) c.Socket.Dispose();
        var loops = new[] { acceptTask, udpTask }.Where(t => t != null).Cast<Task>().ToArray(); await Task.WhenAll(loops); await Task.WhenAll(tasks.Values.ToArray()); stopping.Dispose();
        if (ownsResumptions) resumptions.Dispose();
    }
}
