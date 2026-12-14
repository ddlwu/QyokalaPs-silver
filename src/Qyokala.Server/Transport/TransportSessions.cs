using System.Net.Sockets;
using System.Security.Cryptography;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;

namespace Qyokala.Server.Transport;

public sealed class TransportSessions(TimeProvider? timeProvider = null, TimeSpan? retention = null, int maximum = 128) : IDisposable
{
    // Local retention/resource policy; these are not recovered official-server constants.
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private readonly TimeSpan grace = retention ?? TimeSpan.FromMinutes(2);
    private readonly Dictionary<string, Slot> sessions = new(StringComparer.Ordinal);
    private readonly object sync = new();
    private bool disposed;
    public sealed class Slot(GameApplication app)
    {
        public object Sync { get; } = new();
        public GameApplication App { get; } = app;
        internal long Generation;
        internal ulong Connection;
        internal TcpClient? Socket;
        internal bool Active;
        internal DateTimeOffset Expires;
    }
    public sealed record Lease(Slot Slot, long Generation, byte[] Token, bool Resumed, ulong PreviousConnection)
    {
        // Read under Slot.Sync together with application processing or UDP dispatch.
        public bool IsCurrent => Slot.Active && Slot.Generation == Generation;
    }
    private static string Digest(byte[] token) => Convert.ToHexString(SHA256.HashData(token));
    public Lease Open(ClientFinished finished, TcpClient socket, ulong connection, Func<GameApplication> create)
    {
        if (connection == 0 || finished.Token.Length != SessionWireProfile.TokenBytes || maximum is < 1 or > 4096 || grace <= TimeSpan.Zero || grace > TimeSpan.FromHours(1))
            throw new ProtocolException("Invalid local session configuration");
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            foreach (var expired in sessions.Where(p => !p.Value.Active && p.Value.Expires <= clock.GetUtcNow()).Select(p => p.Key).ToArray()) sessions.Remove(expired);
            Slot slot; byte[] token;
            if (finished.Resuming)
            {
                if (finished.Token.AsSpan().IndexOfAnyExcept((byte)0) < 0 || !sessions.TryGetValue(Digest(finished.Token), out slot!)) throw new ProtocolException("Resume token is unknown or expired");
                token = finished.Token.ToArray();
            }
            else
            {
                if (finished.Token.AsSpan().IndexOfAnyExcept((byte)0) >= 0) throw new ProtocolException("New session contains a resume token");
                if (sessions.Count >= maximum) throw new ProtocolException("Local resumable session capacity reached");
                token = RandomNumberGenerator.GetBytes(SessionWireProfile.TokenBytes);
                var key = Digest(token);
                if (token.AsSpan().IndexOfAnyExcept((byte)0) < 0 || sessions.ContainsKey(key)) throw new ProtocolException("Resume token allocation failed");
                slot = new(create()); sessions.Add(key, slot);
            }
            lock (slot.Sync)
            {
                var previous = slot.Connection;
                slot.Socket?.Dispose();
                slot.Generation = checked(slot.Generation + 1); slot.Connection = connection;
                slot.Socket = socket; slot.Active = true; slot.Expires = DateTimeOffset.MaxValue;
                slot.App.RebindTransport(connection);
                return new(slot, slot.Generation, token, finished.Resuming, previous);
            }
        }
    }
    public void Detach(Lease lease)
    {
        lock (sync) lock (lease.Slot.Sync)
        {
            if (!lease.IsCurrent) return;
            lease.Slot.Socket = null; lease.Slot.Active = false; lease.Slot.Expires = clock.GetUtcNow() + grace;
        }
    }
    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return; disposed = true;
            foreach (var slot in sessions.Values) lock (slot.Sync) { slot.Socket?.Dispose(); slot.Active = false; }
            sessions.Clear();
        }
    }
}
