using Microsoft.Data.Sqlite;
using Qyokala.Server.Protocol;

namespace Qyokala.Server.Storage;

public sealed class ProfileStore : IDisposable
{
    public const int SchemaVersion = 11;
    private readonly SqliteConnection connection;
    private int savepoint;
    public object Sync { get; } = new();
    public string Path { get; }
    public ProfileStore(string path, string schemaPath)
    {
        Path = System.IO.Path.GetFullPath(path); Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        connection = new(new SqliteConnectionStringBuilder { DataSource = Path, ForeignKeys = true, DefaultTimeout = 5, Pooling = false }.ToString());
        connection.Open();
        try
        {
            if (Query("PRAGMA user_version")[0].I("user_version") > SchemaVersion) throw new ProtocolException("Database schema is newer than this server");
            if (!string.Equals(Query("PRAGMA journal_mode=WAL")[0].Text("journal_mode"), "wal", StringComparison.OrdinalIgnoreCase)) throw new ProtocolException("SQLite WAL mode is unavailable for this save location");
            Execute("PRAGMA synchronous=FULL");
            Atomic(() => { Execute(File.ReadAllText(schemaPath)); Execute("PRAGMA user_version=" + SchemaVersion); });
        }
        catch { connection.Dispose(); throw; }
    }
    private SqliteCommand Command(string sql, object[] args)
    {
        var c = connection.CreateCommand(); c.CommandText = sql;
        for (var i = 0; i < args.Length; i++) c.Parameters.AddWithValue("$p" + i, args[i] ?? DBNull.Value);
        return c;
    }
    public int Execute(string sql, params object[] args) { using var c = Command(sql, args); return c.ExecuteNonQuery(); }
    public Message[] Query(string sql, params object[] args)
    {
        using var c = Command(sql, args); using var r = c.ExecuteReader(); List<Message> rows = [];
        while (r.Read())
        {
            if (rows.Count >= 100_000) throw new ProtocolException("Database result exceeds local bound");
            var m = new Message(); for (var i = 0; i < r.FieldCount; i++) m[r.GetName(i)] = r.GetValue(i); rows.Add(m);
        }
        return rows.ToArray();
    }
    public void Atomic(Action action)
    {
        var name = "qy_" + ++savepoint; Execute("SAVEPOINT " + name);
        try { action(); Execute("RELEASE " + name); }
        catch { Execute("ROLLBACK TO " + name); Execute("RELEASE " + name); throw; }
    }
    public byte[] Setting(string name, byte[]? fallback = null)
    {
        var row = Query("SELECT value FROM local_feature_setting WHERE name=$p0", name).FirstOrDefault();
        if (row == null) return fallback ?? [];
        if (row["value"] is not byte[] b || b.Length > 4096) throw new ProtocolException("Stored feature setting is invalid"); return b;
    }
    public void SetSetting(string name, byte[] value)
    {
        if (name.Length > 64 || value.Length > 4096) throw new ProtocolException("Feature setting exceeds bound");
        Execute("INSERT INTO local_feature_setting VALUES($p0,$p1) ON CONFLICT(name) DO UPDATE SET value=excluded.value", name, value);
    }
    public void Backup(string destination)
    {
        using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destination, Pooling = false }.ToString()); target.Open(); connection.BackupDatabase(target);
    }
    public void Dispose() => connection.Dispose();
}
