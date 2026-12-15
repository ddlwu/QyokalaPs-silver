# Quest continuation: environment, letters and scene entry

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

This page records the schema-10 checkpoint. The subsequent
[affinity continuation](AFFINITY.md) adds types 42/53; current coverage is
27 handled types and 10 pending types. The counts below retain this earlier
checkpoint's validation history.

The historical continuation implemented **10 of the previous 22 pending types**; the current configured operations are ported to Rust. The
registry now has **25 handled types and 12 gated types**. Handler coverage is
not a count of working quests or proof of official parity.

The ten additions cover **127 authored action rows**. Their names are local
interpretations of current client tables and native contracts, not recovered
official server enum names. Each retains `runtime_verified: false`.

## Added handlers

| Type | Rows | Local behavior |
| --- | ---: | --- |
| 18 | 31 | Resolve the stage to its case and wait for saved completion, including ending paths. |
| 26 | 19 | Set authored minutes through `SC_GAMETIME_SLIP_NTF`, preserving weather and the tracked-task lock. |
| 31 | 5 | Unlock/select the savepoint in its destination world, including selection before returning from a parallel world. |
| 37 | 1 | Apply the derived weather value without changing the current minute. |
| 41 | 7 | Wait for an actual letter reply with its specified option; zero accepts any reply. |
| 44 | 26 | Stage authored map/position/rotation for a later admitted entry. |
| 47 | 12 | Restrict authored function IDs for the owning puzzle quest. |
| 48 | 12 | Release that quest's restrictions, preserving other owners. |
| 49 | 10 | Begin the namespaced child if absent; preserve existing/finished child progress. This mapping particularly needs a matching official trace. |
| 50 | 4 | Wait for saved letter reading; delivery alone is insufficient. |

Interactive actions still require the correct active step, world and client
signal. Effects and receipts commit together. Retries and checkpoint rewinds
cannot repeat an already committed effect.

### Letters

`Letters.cs` handles native list/read/reply/reward/page-open requests and the
receive notification. Hash-pinned metadata contains 119 letters and 70 reply
options. The local quest-receive trigger is derived from self-referential
OpenLetterUI quests. Other delivery events and delays remain gated.

Text replies validate the template and reject submitted items. Item replies
validate the complete native `item_id`/`count` list and spend it atomically.
Retries cannot charge twice. The supported quest reply event preserves an
existing child. Affinity submissions and unrecovered events remain blocked.
Fixed letter rewards use the real economy and a saved claim flag.

### Scene entry and restrictions

Positions use Unreal centimeters, Z up; authored pitch/yaw/roll is in degrees.
Values are rounded to the native integer vector. A staged spawn does not move
the character or authorize travel. Normal map admission must succeed first.
`SC_MAP_READY_NTF` carries position and rotation; `SC_FIN_ENTER_MAP` has position
and no rotation field in this build.

Reconnect and entry retries retain the admitted transform until the first
matching location acknowledgement. Old TCP/UDP coordinates cannot consume it.
The local acknowledgement radius is 5,000 cm, a defensive policy rather than
a recovered official constant. Explicit teleport/savepoint entry discards a
queued quest spawn. Type-44 rows without immediate travel particularly need
gameplay verification; they stage a transform rather than force movement.

Function restrictions persist per role, quest namespace and task. Queries and
updates send the complete native `system_id_list`. Release/completion removes
only the owning quest's restrictions.

## Twelve unresolved types

These remain incomplete and emit deduplicated pending diagnostics.

| Type | Missing behavior/data |
| --- | --- |
| 9, 10 | Legacy evidence `10001.0` is absent; paired operation meanings are unknown. |
| 23 | World/return-context behavior and optional flag. World-100 parameters also occur while running in world 212; map-equality would deadlock them. |
| 27 | Item/secondary-ID meaning across use, reading or decryption, including zero-item forms. |
| 28 | Dungeon IDs resolve, but unlock, completion-count and wait semantics are unknown. |
| 33, 43 | Zero parameters do not identify an operation or native state field. |
| 42, 53 | Affinity-gifting state and completion predicate for character 1004. It is not a gacha pool. |
| 51 | Start, complete, reset or wait semantics for the tutorial group. |
| 52 | Unlock, open or purchase semantics for shop 202. |
| 54 | Quest operation and final boolean polarity; activation, cancellation and completion differ. |

The registry and content audit provide a per-type `reason` and `next_evidence`.
`QUEST_SERVER_ACTION_PENDING` includes task, step, action, authored world and
all three parameters. The shortest verification is a matching official
request/response and before/after state for the named action. No unconditional
success handler substitutes for that missing behavior.

## Storage and verification

Schema 10 adds `qy_letter`, `qy_quest_function` and `qy_quest_spawn` without
changing existing progress rows. Use the backup command for a live WAL save.

```powershell
cargo test --workspace --locked
.\target\release\qyokala-server.exe --data server --audit-content
```

The Release suite passed **2,044 assertions with a private city-save fixture**,
including native entry, old TCP/UDP positions, overlapping restrictions,
invalid transforms, letter cost rollback, wrong reply options, reward retries
and reopening. See [VALIDATION.md](VALIDATION.md) for public-export results.
No gameplay run is claimed for these ten mappings. Official files, archives,
keys, mods and user saves are not changed or published.
