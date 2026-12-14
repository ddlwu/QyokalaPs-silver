using Microsoft.Data.Sqlite;
using Qyokala.Server.Storage;

internal static class StorageConcurrencyChecks
{
    public static void Run(string data, string temp, Action<bool, string> check)
    {
        var path = Path.Combine(temp, "concurrent-reader.sqlite3");
        var backup = Path.Combine(temp, "concurrent-reader-backup.sqlite3");
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            db.SetSetting("concurrency_fixture", [1]);
            using var observer = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()); observer.Open();
            using (var snapshot = observer.BeginTransaction())
            {
                using var read = observer.CreateCommand(); read.Transaction = snapshot; read.CommandText = "SELECT value FROM local_feature_setting WHERE name='concurrency_fixture'";
                check(((byte[])read.ExecuteScalar()!)[0] == 1, "Read-only gameplay observer establishes its original SQLite snapshot");
                db.Atomic(() => db.SetSetting("concurrency_fixture", [2]));
                check(db.Setting("concurrency_fixture")[0] == 2 && ((byte[])read.ExecuteScalar()!)[0] == 1, "Gameplay writes commit while a read-only snapshot remains open without blocking or changing the observer's snapshot");
                snapshot.Commit();
            }
            using var fresh = observer.CreateCommand(); fresh.CommandText = "SELECT value FROM local_feature_setting WHERE name='concurrency_fixture'";
            check(((byte[])fresh.ExecuteScalar()!)[0] == 2, "A renewed read-only observation sees the committed gameplay state");
            db.Backup(backup);
        }
        using var saved = new ProfileStore(backup, Path.Combine(data, "schema.sql"));
        check(saved.Setting("concurrency_fixture")[0] == 2 && saved.Query("PRAGMA quick_check")[0].Text("quick_check") == "ok", "SQLite backup API captures committed WAL content and reopens independently with valid integrity");
    }
}
