# Database integration

The Rust backend uses **SQLite** through `rusqlite`, with a bundled SQLite
library and no ORM or external database service. Each username has its own
profile, rather than sharing a fixed-role save.

## Account ownership and files

| Path under the state directory | Contents |
| --- | --- |
| `accounts.sqlite3` | Canonical usernames, salted Argon2 hashes, immutable tutorial mode and ticket digests |
| `profiles/<numeric-account-id>.sqlite3` | That account's gameplay state |

The default state directory is `server/state/rust`. Role IDs are
`10000 + account ID`; names are never used as paths. HTTP ownership derives
from a verified cookie, and native ownership from authenticated account binding.
Another role ID in a request does not select another profile.

Registration commits the account identity before profile creation. A failed
first initialization is retried transactionally by that owner. New profiles
follow `server/profile-defaults.json`; existing rows are not reset at login.
Play/Skip is fixed when the account is created.

The legacy fixed-role save is not automatically imported. Keep an untouched
backup before any future import; copying only its gameplay tables does not
create a valid Rust account relationship.

## Transactions and schema

Profiles use WAL, foreign keys, a five-second busy timeout and durable commits.
Supported schema versions are 0 through 12 and are upgraded transactionally
to **12**. Future versions are rejected. The schema source is
`server/schema.sql`.

Each application request runs in a savepoint. Nested asset operations have
their own savepoints; cost, reward, receipt and notification encoding belong
to the same transaction. A failure rolls back prior writes. In-memory battle,
team, menu and travel snapshots are restored on application failure.

SQL statements bind parameters. For example, a handler with an open profile uses:

```rust
let count: i64 = db.query_row(
    "SELECT COALESCE(SUM(count), 0) FROM offline_inventory WHERE role=?1 AND item=?2",
    rusqlite::params![role_id, item_id],
    |row| row.get(0),
)?;
```

Database work runs on bounded blocking workers; the Tokio reactor does not hold
a synchronous SQLite connection across an await.

## Gameplay tables

| Tables | Purpose |
| --- | --- |
| `qy_player`, `qy_character`, `qy_character_growth` | Role/map and owned character progression |
| `qy_team`, `qy_saved_team` | Protobuf team state and active members |
| `qy_wallet`, `offline_inventory` | Canonical currency balances and bounded stacks |
| `qy_equipment`, `qy_motive` | Native instance ownership/progression BLOBs |
| `qy_recipe`, `qy_reward_receipt`, `qy_asset_audit` | Crafting unlocks, idempotent grants and asset audit |
| `qy_gacha_state`, `qy_gacha_draw`, `qy_gacha_overflow` | Local pool counters, paid draw history and durable excess duplicate rewards |
| `offline_quest`, `offline_quest_action`, `offline_quest_variable`, `offline_quest_track` | Quest lifecycle, action/variable progress and tracking |
| `qy_quest_signal`, `qy_quest_effect`, `qy_quest_pending` | Client signals, one-time effects and pending reasons |
| `qy_quest_function`, `qy_quest_spawn`, `qy_letter` | Owned restrictions, staged spawn and native letters |
| `qy_guide_state`, `qy_guide_event`, `qy_unlock` | Guide progress, conditions and owned unlock markers |
| `qy_case` | Bounded native case state, clue/evidence ownership, stages and claims |
| `qy_affinity`, `qy_affinity_day`, `qy_affinity_task_gift` | Acquaintance progression and ordinary/task gift quotas |
| `qy_world_skill_tree`, `qy_world_skill_node` | Remaining points and trained skill levels |
| `qy_savepoint`, `qy_savepoint_current`, `offline_position` | Travel ownership, selection and centimeter positions |
| `qy_objective_progress`, `qy_activity_claim`, `qy_shop_purchase` | Monotonic menu goals, one-time claims and purchase counters |
| `qy_vehicle`, `qy_furniture`, `qy_silver_creature` | Supported ownership records |
| `qy_setting_version`, `qy_setting_module`, `qy_setting_entry`, `qy_custom_setting` | Validated settings and versions |
| `offline_chat_conversation`, `offline_chat_message` | Per-account local chat and read state |
| `local_feature_setting` | Bounded selections, environment, travel intents and return snapshots |

Team/instance/case BLOBs use the matching protobuf descriptors, not JSON guesses.
Currency aliases migrate using the maximum known balance, rather than summing
aliases. Reward/effect receipts survive replay where needed to prevent duplicate
grants. Skip checkpoints carry explicit receipts without granting rewards.

Map intent and committed position are separate. `qy_player.map` changes at
confirmed arrival. Parallel-world return records retain the immutable entry
position and scoped unfinished-quest resume permission; do not use a manual
database edit as travel authorization.

## Backup and restore

Stop the backend before copying **the entire state directory**, including the
registry, profiles and any WAL/SHM sidecars. Keep the original and copy to a new
backup directory. Copying only one live .sqlite3 file can omit committed WAL pages.
For an online backup, use a SQLite-aware backup tool for every database.

The removed legacy `db` CLI is not a Rust command. Current Rust options are
listed in [RUNNING.md](RUNNING.md). Restore with the backend stopped, preserving
account/profile filenames and a backup of current data. Do not replace files
under an active connection. Saves, chats, tickets and backups remain private
and are excluded from Git.
