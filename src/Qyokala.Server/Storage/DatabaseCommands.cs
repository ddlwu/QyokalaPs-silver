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
        foreach (var table in new[] { "qy_player", "qy_case", "qy_world_skill_tree", "qy_world_skill_node", "qy_vehicle", "qy_character", "qy_character_growth", "qy_character_skin", "qy_team", "qy_saved_team", "qy_talent", "qy_constellation", "qy_savepoint", "qy_savepoint_current", "qy_shop_purchase", "qy_activity_claim", "qy_gacha_state", "qy_gacha_receipt", "qy_gacha_draw", "qy_gacha_overflow", "qy_energy", "qy_objective_progress", "offline_inventory", "qy_wallet", "qy_equipment", "qy_motive", "qy_recipe", "qy_progression", "qy_reward_receipt", "qy_asset_audit", "qy_unlock", "qy_book_read", "qy_furniture", "qy_silver_creature", "qy_guide_state", "qy_guide_event", "qy_quest_signal", "qy_quest_effect", "qy_quest_pending", "qy_quest_function", "qy_quest_spawn", "qy_letter", "qy_affinity", "qy_affinity_day", "qy_affinity_task_gift", "offline_quest", "offline_chat_message", "offline_position" })
        {
            using var exists = source.CreateCommand(); exists.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$name"; exists.Parameters.AddWithValue("$name", table);
            if (Convert.ToInt64(exists.ExecuteScalar()) == 0) { counts[table] = null; continue; }
            using var count = source.CreateCommand(); count.CommandText = "SELECT COUNT(*) FROM " + table; counts[table] = count.ExecuteScalar();
        }
        object[] Snapshot(string table, string sql)
        {
            if (!counts.TryGetValue(table, out var available) || available == null) return [];
            using var command = source.CreateCommand(); command.CommandText = sql; using var reader = command.ExecuteReader(); List<object> rows = [];
            while (reader.Read())
            {
                if (rows.Count >= 128) break;
                Dictionary<string, object?> values = []; for (var i = 0; i < reader.FieldCount; i++) values[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                rows.Add(values);
            }
            return rows.ToArray();
        }
        var activeQuests = Snapshot("offline_quest", "SELECT role,type,task,step,activated FROM offline_quest WHERE finished=0 ORDER BY role,type,task LIMIT 128");
        var pendingActions = Snapshot("qy_quest_pending", "SELECT role,type,task,action,reason FROM qy_quest_pending ORDER BY role,type,task,action LIMIT 128");
        var pendingRewards = Snapshot("qy_reward_receipt", "SELECT role,source,reward,detail FROM qy_reward_receipt WHERE state='pending' ORDER BY role,source LIMIT 128");
        var worldSkillTrees = Snapshot("qy_world_skill_tree", "SELECT role,tree,points FROM qy_world_skill_tree ORDER BY role,tree LIMIT 128");
        var worldSkillNodes = Snapshot("qy_world_skill_node", "SELECT role,node,level FROM qy_world_skill_node ORDER BY role,node LIMIT 128");
        Console.WriteLine(JsonSerializer.Serialize(new { database = path, quick_check = integrity, tables = counts, active_quests = activeQuests, pending_actions = pendingActions, pending_rewards = pendingRewards, world_skill_trees = worldSkillTrees, world_skill_nodes = worldSkillNodes }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
