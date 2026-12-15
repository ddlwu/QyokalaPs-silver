# Database integration

The C# backend uses one **SQLite** file, defaulting to `server/state/offline.sqlite3`. It uses `Microsoft.Data.Sqlite` directly, without an ORM or additional database service. The Windows publish includes the native library.

## Connections and transactions

`Storage/ProfileStore.cs` opens a connection with `ForeignKeys=true`, a five-second timeout, and pooling disabled. The gate serializes access through `ProfileStore.Sync`. Queries return snapshots and close readers; SQL uses parameters such as `$p0` and `$p1`.

The local save uses SQLite WAL mode with `synchronous=FULL`. A passive reader
can retain a consistent snapshot while gameplay commits newer data. This
prevents a diagnostic read from holding the writer behind a rollback-journal
read lock. WAL mode must be supported by the chosen local save location.
Use the `db backup` command or SQLite's backup API for a live save; copying
only the `.sqlite3` file can omit committed pages still in its `-wal` file.

The idempotent schema is in `server/schema.sql`. Saves with `PRAGMA user_version=0` through `10` are accepted and upgraded transactionally to schema version `11`. Versions above `11` are rejected. Older backend builds reject the newer version, preventing silent reuse of incompatible state semantics. Keep a backup before upgrading or downgrading.

Schema 10 adds `qy_letter`, `qy_quest_function` and `qy_quest_spawn`. `db status`
includes their row counts. See [quest continuation](QUEST-CONTINUATION.md).

Schema 11 adds saved acquaintance state, the shared ordinary gift period and
authored quest gift allowances in `qy_affinity`, `qy_affinity_day` and
`qy_affinity_task_gift`. See [AFFINITY.md](AFFINITY.md) for actual handlers,
local policies and the remaining return-gift gate.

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
| `qy_vehicle` | Owned vehicle instances, unique per role/template. |
| `qy_case` | Per-role case ownership and bounded native `ProcessingCase` state, including clues, phases, evidence, performance flags and reward state. |
| `qy_world_skill_tree`, `qy_world_skill_node` | Remaining points per native tree and actual trained node levels. |
| `qy_team` | `msg.TeamData` protobuf BLOB and active slot. |
| `qy_setting_version`, `qy_setting_module` | Settings versions per role/module. |
| `qy_setting_entry`, `qy_custom_setting` | BLOB values and custom-setting versions. |
| `qy_saved_team` | Persisted team definitions; `qy_team` retains the active team and member. |
| `qy_savepoint`, `qy_savepoint_current` | Unlocked savepoints and selected point per world. |
| `qy_talent`, `qy_constellation` | Owned character node levels and active points. |
| `qy_shop_purchase`, `qy_activity_claim` | Purchase audit counts and one-time milestone reward claims. |
| `qy_gacha_state`, `qy_gacha_draw`, `qy_gacha_overflow` | Configured pool counters, history and local excess duplicate-reward reserve. |
| `qy_gacha_receipt` | Legacy records retained unchanged for inspection; native analytics IDs no longer deduplicate draws. |
| `qy_energy` | Stamina, recovery anchor and reserved satiety state. |
| `qy_objective_progress` | Monotonic Phase Plan/achievement progress and first-observed completion timestamps. |
| `offline_inventory` | Item counts per role/ID, subject to `HoldLimit`. |
| `offline_chat_conversation`, `offline_chat_message` | Local conversations, read sequences, and messages. |
| `offline_quest` | Tasks, steps, activation, and completion state. |
| `offline_quest_action`, `offline_quest_variable` | Persistent action and variable progress. |
| `offline_quest_track` | Quest tracking by `C_WorldData` world ID, rather than map-package ID. |
| `offline_position` | Integer centimeter coordinates with Z up. |
| `local_feature_setting` | Language, feature selections, and quest maps. |
| `local_role` | Compatibility table for the older account application. |

Role `1337`, teams, and slots follow a single-local-profile policy. Content IDs come from the build catalog. A login name is not a multiplayer account. New profiles create the level-1 male protagonist and opening quest; existing profiles are not reset. Team BLOBs are decoded with the build descriptors, not treated as JSON.

Schema 12 adds `qy_gacha_overflow(role,item,count)` for the explicitly local
full-stack duplicate-reward reserve. It preserves excess gacha awakening items
until inventory room opens; awarding and delivery are atomic. Existing rows
are retained. [Motive Amplify](MOTIVE-AMPLIFY.md) persists level/EXP in existing
`qy_motive` BLOBs and needs no separate growth table.

Schema 9 adds persistent [world skill trees](WORLD-SKILLS.md). Native upgrade
costs and levels commit atomically. Initial zero-point balances and explicit
admin funding are local policy; official earning triggers remain unavailable.

Schema 8 adds `qy_case` without resetting earlier profiles. Hidden case markers
and first-completion stage receipts use `qy_unlock`; case rewards reuse the
transactional economic receipt tables. See [cases](CASES.md).

Schema 7 adds `qy_vehicle`. Vehicle skins use `qy_unlock` kind `vehicle_skin`;
`vehicle_equipped_<role>` validates the selected owned instance and skin.
Bounded `world_clock_<role>` stores environment time, weather, lock and clock
anchors. `parallel_return_<role>` retains the exact main-world/parallel-map
pair and native return-position mode across interrupted loading. These settings
live in `local_feature_setting`; they do not contain account credentials.

Schema 6 adds objective state without resetting existing profiles. Reward
claims use `qy_unlock` kinds `newbie_claim`, `newbie_stage_claim`,
`achievement_claim` and `achievement_group_claim`. Store counters use the
separate `store:permanent` period in `qy_shop_purchase`. Static purchases and
claims share the application's nested transaction boundary. See the
[menu audit](MENU-AUDIT.md) for supported conditions and local stage policy.

Fast-travel ownership uses existing `qy_unlock` kinds `teleport`, `map` and
`subregion`, plus `qy_savepoint`. `story_spawn_repair` marks a handled story
position handoff or legacy correction. The bounded JSON value
`local_feature_setting.map_entry_point_<role>` retains a selected native point
until arrival confirmation; it is separate from the source/target travel intent.
These changes require no schema beyond version 6. See [fast travel](FAST-TRAVEL.md).

Accepted story travel uses `local_feature_setting.pending_map_travel_<role>`
to retain a bounded ASCII source/target pair until arrival. This records intent;
`qy_player.map` remains the committed source until a matching map-finish request.
Reconnect revalidates the intent against the active quest and resumes its target.
Arrival atomically commits the map, completes the matching quest action and
removes the intent. Do not manually set this field to unlock unrelated maps.
See [story map transitions](STORY-MAP-TRAVEL.md).

Local settings limits are 32 modules, 256 keys per module, 256 custom keys, 4096 bytes per value, and 1 MiB of total values. These are server storage policies, not claimed official client limits.

The C# economy adds `qy_wallet`, `qy_equipment`, `qy_motive`, `qy_progression`,
`qy_character_growth`, `qy_recipe`, `qy_reward_receipt`, and `qy_asset_audit`.
Wallets store absolute balances by verified money type; equipment/motives
have persistent instance IDs. Reward receipts prevent repeated grants and
record pending failures. Successful quest receipts survive quest resets.
Initialization adds tables without replacing existing progress. Legacy currency
aliases migrate using their highest known stack balance. See
[economy migration and reward semantics](ECONOMY.md#quest-rewards-and-save-compatibility).

Version 3 also stores `qy_unlock`, `qy_book_read`, `qy_character_skin`,
`qy_furniture`, `qy_silver_creature`, `qy_quest_signal`, `qy_quest_effect`,
and `qy_quest_pending`. Quest effects and signals have separate lifetimes:
checkpoint replay removes stale signals without duplicating committed item
effects. `db status` reports bounded active/pending quest and reward rows
without opening the database for writing. See [quest action diagnostics](QUEST-ACTIONS.md).

Version 4 adds `qy_guide_state` and `qy_guide_event` for native rookie-guide
start/completion reports and persisted condition indices. Duplicate reports
are idempotent; older event snapshots do not erase completed conditions.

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

City Events retains schema 6. Bounded `local_feature_setting` entries named
`signin_attendance_<role>_<activity>` hold accrued attendance days and the
last observed local date; `qy_unlock` kinds `signin_<activity>` hold committed
reward-day receipts. Attendance alone does not grant items. Each sign-in
claim commits its assets and receipts in one SQLite transaction. The local
Revelation profile uses the gacha state, draw and overflow tables; changing
its rules does not reset saved counters automatically. Legacy action receipts
are preserved without suppressing new native requests.
