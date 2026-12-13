using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Qyokala.Server.Storage;

public static class DatabaseCommands
{
    public static void Run(string[] args)
    {
        if (args.Length == 0 || args[0] is not ("init" or "status" or "backup")) throw new ArgumentException("Usage: db init|status|backup --database <path> [--destination <new-path>]");
        var path = Path.GetFullPath("server/state/offline.sqlite3"); string? destination = null;
        for (var i = 1; i < args.Length; i++)
        {
            var option = args[i]; if (++i >= args.Length) throw new ArgumentException("Missing db option value");
            if (option == "--database") path = Path.GetFullPath(args[i]); else if (option == "--destination") destination = Path.GetFullPath(args[i]); else throw new ArgumentException("Unknown db option");
        }
        if (args[0] == "init")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var guard = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            using var store = new ProfileStore(path, Path.Combine(AppContext.BaseDirectory, "data/schema.sql")); Console.WriteLine("Database initialized: " + path); return;
        }
        if (!File.Exists(path)) throw new ArgumentException("Database does not exist: " + path);
        using var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 5 }.ToString()); source.Open();
        if (args[0] == "backup")
        {
            if (destination == null) throw new ArgumentException("Backup requires --destination");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using (new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destination, Pooling = false }.ToString()); target.Open(); source.BackupDatabase(target);
            using var verify = target.CreateCommand(); verify.CommandText = "PRAGMA quick_check"; if ((string?)verify.ExecuteScalar() != "ok") throw new InvalidOperationException("Backup integrity check failed");
            Console.WriteLine("Verified SQLite backup: " + destination); return;
        }
        using var check = source.CreateCommand(); check.CommandText = "PRAGMA quick_check"; var integrity = check.ExecuteScalar();
        Dictionary<string, object?> counts = [];
        foreach (var table in new[] { "qy_player", "qy_character", "qy_team", "offline_inventory", "offline_quest", "offline_chat_message", "offline_position" })
        {
            using var exists = source.CreateCommand(); exists.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$name"; exists.Parameters.AddWithValue("$name", table);
            if (Convert.ToInt64(exists.ExecuteScalar()) == 0) { counts[table] = null; continue; }
            using var count = source.CreateCommand(); count.CommandText = "SELECT COUNT(*) FROM " + table; counts[table] = count.ExecuteScalar();
        }
        Console.WriteLine(JsonSerializer.Serialize(new { database = path, quick_check = integrity, tables = counts }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
