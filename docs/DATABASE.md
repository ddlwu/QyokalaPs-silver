# Database integration

The C# backend uses one **SQLite** file, defaulting to `server/state/offline.sqlite3`. It uses `Microsoft.Data.Sqlite` directly, without an ORM or additional database service. The Windows publish includes the native library.

## Connections and transactions

`Storage/ProfileStore.cs` opens a connection with `ForeignKeys=true`, a five-second timeout, and pooling disabled. The gate serializes access through `ProfileStore.Sync`. Queries return snapshots and close readers; SQL uses parameters such as `$p0` and `$p1`.

The idempotent schema is in `server/schema.sql`. Python saves with `PRAGMA user_version=0` are accepted and upgraded to version `1`. Versions above `1` are rejected. Future schema changes still require explicit migrations and backups.

Transactions use nested savepoints through `ProfileStore.Atomic`. Application requests are wrapped in transactions. Settings are validated after merging; failures roll back both values and versions.

Example query from a handler already holding the application lock:

```csharp
var row = db.Query(
    "SELECT count FROM offline_inventory WHERE role=$p0 AND item=$p1",
    roleId, itemId).FirstOrDefault();
long count = row?.I("count") ?? 0;
```

Persistent handlers use the same `ProfileStore` instance, include the role in their keys, and validate values before writing. Replacing SQLite with a network database requires storage, query, and transaction migration, rather than a connection-string change alone.

## Tables

| Table | Contents |
| --- | --- |
| `qy_player` | Local role, name, and last map. |
| `qy_character` | Character instances, role, content ID, and level. |
| `qy_team` | `msg.TeamData` protobuf BLOB and active slot. |
| `qy_setting_version`, `qy_setting_module` | Settings versions per role/module. |
| `qy_setting_entry`, `qy_custom_setting` | BLOB values and custom-setting versions. |
| `offline_inventory` | Item counts per role/ID, subject to `HoldLimit`. |
| `offline_chat_conversation`, `offline_chat_message` | Local conversations, read sequences, and messages. |
| `offline_quest` | Tasks, steps, activation, and completion state. |
| `offline_quest_action`, `offline_quest_variable` | Persistent action and variable progress. |
| `offline_quest_track` | Quest tracking by `C_WorldData` world ID, rather than map-package ID. |
| `offline_position` | Integer centimeter coordinates with Z up. |
| `local_feature_setting` | Language, feature selections, and quest maps. |
| `local_role` | Compatibility table for the older account application. |

Role `1337`, teams, and slots follow a single-local-profile policy. Content IDs come from the build catalog. A login name is not a multiplayer account. New profiles create the level-1 male protagonist and opening quest; existing profiles are not reset. Team BLOBs are decoded with the build descriptors, not treated as JSON.

Local settings limits are 32 modules, 256 keys per module, 256 custom keys, 4096 bytes per value, and 1 MiB of total values. These are server storage policies, not claimed official client limits.

## C# administration

After building:

```powershell
dotnet src/Qyokala.Server/bin/Release/net10.0/Qyokala.Server.dll db init --database server/state/offline.sqlite3
dotnet src/Qyokala.Server/bin/Release/net10.0/Qyokala.Server.dll db status --database server/state/offline.sqlite3
dotnet src/Qyokala.Server/bin/Release/net10.0/Qyokala.Server.dll db backup --database server/state/offline.sqlite3 --destination logs/backups/save-01.sqlite3
```

The published executable accepts the same `db` arguments. `init` creates the schema; the profile is created when the first application session is established. `status` opens the database read-only, checks integrity, and counts the main tables. `backup` uses the SQLite backup API followed by `quick_check`; its destination must not already exist.

Migrate without changing the original save:

```powershell
# Stop the old backend first.
.\publish\win-x64\Qyokala.Server.exe db backup --database server/state/old-save.sqlite3 --destination server/state/save-csharp.sqlite3
.\publish\win-x64\Qyokala.Server.exe db status --database server/state/save-csharp.sqlite3
.\publish\win-x64\Qyokala.Server.exe --database server/state/save-csharp.sqlite3
```

Restore only after stopping the server. Preserve a backup of the current save, select an integrity-checked backup, then run against that file or a fresh copy. Do not replace a database underneath an active connection. There is no automatic importer for unrelated backends. Saves, chats, logs, and backups are ignored by Git.
