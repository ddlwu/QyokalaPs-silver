# Server quest actions and collectible continuation

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

Configured runtime handlers are Rust. They use the account-owned SQLite profile,
encrypted protocol, and connection DLL. No official game file is modified.
Backend tests do not establish gameplay. Runtime checks use isolated save copies.

## Implemented action rules

`quest_action_rules.json` binds the following local implementation names to
the matching client build. Its manifest records source hashes. These twenty-four
mappings are **derived from authored client tables**, rather than captured
official server code or confirmed gameplay. `runtime_verified` remains false
and the coverage audit reports them separately.

| Authored server type | Implemented behavior | Evidence and execution gate |
| --- | --- | --- |
| 1 | Grant authored `item#quantity` pairs | Paired with type-2 removal of the same quest items; waits for nonautomatic client interactions/position actions. |
| 2 | Spend authored item pairs | Validates the complete cost and rolls back all deductions if any component is missing. |
| 3 | Wait for actual ownership | Checks stacks, wallets, owned characters, equipment/motive instances, and supported permanent unlocks. |
| 6 | Wait for team level | Compares the authored threshold with persisted team progression. |
| 42, 53 | Actual quest gifting and dedicated quota | [Native affinity](AFFINITY.md) prepares quota before the client guide finishes and requires a real corresponding gift; preparing quota does not complete the guide. |
| 18, 26, 31, 37, 41, 44, 47, 48, 49, 50 | Environment, letters, scene entry, restrictions and namespaced children | See [quest continuation](QUEST-CONTINUATION.md) for the ten additional derived mappings and their verification limits. |
| 15 | Start an authored main subquest | The city parent action `110010600` references subquest `11000`; its initial cutscene step `1100100` is preserved. |
| 20 | Wait for a completed subquest | Uses the authored task ID and namespace, including main-quest parents waiting on a POI quest. |
| 7 | Unlock the authored case | Current-build case IDs; missing legacy references remain pending. |
| 8 | Grant all authored clue IDs | Hash-separated IDs are one atomic operation with an effect receipt. |
| 17 | Wait for clue ownership | All referenced clues must exist; explicit mode 2 remains gated pending recovery. |
| 34 | Advance the eligible task stage | All 60 parameter pairs refer to authored Task stages; no stage skipping. |
| 35 | Hide the referenced case | Retains owned state and suppresses duplicate native hide notifications. |
| 36 | Wait for actual stage completion | Includes retained ending paths after checkpoint traceback. |

Existing type 4 map arrivals and type 46 authorized map travel retain their
separate validated handlers. Type 0 remains the validated client-report path.
Automatic server actions run only in the matching world. Interactive actions
need a valid report for the current quest step. Authored default client action
types 0 and 2 can be evaluated without a client signal.

The pump is bounded to 64 passes, 2,048 active rows per pass, and bounded item
lists. It runs after handled requests in an entered map; it does not fast-forward
client cutscenes or produce input. Pending conditions preserve the step and
record a specific reason. Changes to a pending reason produce a JSONL event;
unchanged reasons do not flood the log.

`qy_quest_signal` retains a received interaction while its server condition is
waiting. `qy_quest_effect` prevents replaying committed item/subquest effects
after duplicate packets or checkpoint rewind. Reset/rollback clears stale
signals and pending reasons while preserving committed effect receipts.
Finished quest reward receipts remain independent and exactly-once.

## Collectibles added in this continuation

- Books now retain permanent ownership, resolve verified BookUIID/ItemID
  mappings, and record reads. Duplicate permanent book rewards are idempotent.
- Profile portraits, frames, titles, and decorations have native unlock
  notifications, actual default unlocks, persistent selection, and full-query
  responses. Unsupported IDs cannot be selected.
- Character skins validate the actual owner, unlock item, and bonus unlocks.
  Changing a skin cannot replace the protagonist with another character.
- Furniture vouchers convert to native furniture inventory IDs and counts.
  Native inventory queries and updates work; house placement remains
  explicitly unsupported, so ownership does not imply a working housing editor.
- Forty-eight creature-voucher definitions resolve to eleven actual silver
  creature templates. They create unique instances, use configured base
  levels, and support owned selection/unsummoning through native messages.
  The matching client computes world-level scaling and initializes quality
  to one in its native instance reader. Combat behavior, breeding, release,
  and institute progression have not been validated and remain incomplete.

`collectibles.json` contains only identifier/default/ownership mappings and
numerical creature metadata. It does not distribute book text, textures,
original Lua, keys, or account data. Its loader validates SHA-256 and build
identity before serving requests.

## Remaining implementation gaps

The [updated C# coverage report](content-coverage-cases-20261215.json)
lists each unresolved item and action. There are **540 gated item definitions**,
down from 990 at the previous checkpoint. Of these, 490 refer to drop graphs
whose `P_SubDropTable_System` rows contain only IDs. The embedded schema names
conditions, fixed drops, and server `S_DropGroupTable` references, but those
values are absent from the installed row payloads. A reward preview is not a
drop distribution. No probabilities or replacement loot are invented.

The remaining item categories require unavailable templates, expiration rules,
buff application, or the corresponding progression systems. Vehicle skins
are now supported; see [world mechanics](WORLD-MECHANICS.md).
Two quest reward IDs, 92140001 and 92140002, are absent from the installed
system/mono tables. The other **126 of 128** distinct quest reward references
now have grant handlers for every defined component; real capacity and
ownership checks can still leave a particular grant pending.

Ten server action types remain unimplemented:
`9, 10, 23, 27, 28, 33, 43, 51, 52, 54`.
Their numeric parameters exist, but the original server enum/behavior does
not. Implementing them as unconditional success would skip authored systems
and is not official parity. The shortest next verification is the user's
city quest run: inspect the exact pending action/step, correlate its visible
trigger with logged requests, and capture a matching official response or
provide the original server rule for that type. Random drops additionally
need the matching server-side drop-group data.

## Validation and diagnostics

The initial collectible continuation passed **838 assertions** with six local ciphertext fixtures
and compatibility checks on a private city-save backup. Tests include real
authored action IDs, multi-item rollback, interaction gating, world mismatch,
subquest namespace checks, preserving child cutscenes, duplicate/rewound
effects, books, cosmetics, skins, furniture, creature ownership, and tutorial
report persistence and retry acknowledgement.
No assertion here claims a completed live campaign.
Current results and evidence requirements are documented in
[QUEST-CONTINUATION.md](QUEST-CONTINUATION.md).

Current Rust checks:

```powershell
cargo test --workspace --locked
.\target\release\qyokala-server.exe --data server --audit-content
```

The former `db status` report showed up to 128 active quests, pending actions,
and pending rewards along with integrity and table counts. JSONL distinguishes
`QUEST_SERVER_ACTION_PENDING`, `QUEST_SERVER_ACTION_COMPLETED`, protocol
rejections, and internal exceptions. Action completion diagnostics explicitly
label the six derived rules as awaiting runtime verification.

Schema version 3 adds collectible ownership and quest-action receipts. It
transactionally upgrades versions 0–2 without replacing the save. Keep the
pre-upgrade backup for downgrading; older version-2 builds reject version 3.

Schema version 4 adds tutorial state and event conditions. The native client
reports guide completion without `step_id`; the response echoes zero so its
pending-report queue can match and remove the report. Step-start replies echo
the exact platform step. Completed guides cannot be reopened by late packets.
The handler validates the 343 actual platform-guide rows and reachable steps
from the 824 installed step definitions; it does not invent missing graph
links. Event conditions are bounded to the three configured slots and persist
as a union, while acknowledgements echo each exact request snapshot.

Live observation of the version-3 session recorded parent action 110010600
running, child quest 11000 completing, and parent quest 11001 reaching step
11001121. This establishes client/backend progression for that path, not
visual cutscene accuracy or complete official behavior. The subsequently
identified missing rookie-guide reports are fixed in the staged version-4
publish; that patch has not replaced the user's running session.
