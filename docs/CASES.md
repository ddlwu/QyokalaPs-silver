# Cases and Evidence Board

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

The backend implements native case ownership, clue acquisition, board placement,
deduction, publication, checkpoint rollback/traceback, evidence decryption,
performance flags and supported reward claims in Rust. State persists in schema 8 SQLite;
official client files are not changed.

## Build-matched definitions

`case_mechanics.json` contains 28 cases, 238 server stages, 221 clues, one
evidence definition, 261 client stages, eight placement overrides and 31
performance identifiers. It is an allowlist of numeric interoperability data,
not a distribution of game scripts, story translations, assets or keys.
Its manifest pins the client identity and content hash. Table layers with
patch suffixes 0, 7, 8, 10, 11 and 13 were checked; the selected case table
payloads last changed in layer 7.

The current native protocol uses `ClueStatus` records with `gain_time` and
`deduced`, and `ProcessingCase.video_played_ids`. An older repeated-clue-ID
notification is not compatible with this build.

## Acquisition and quest integration

The following server-action mappings are derived from authored parameter
references and current native contracts. Their local operation names are not
recovered official enum symbols; `runtime_verified` remains false.

| Type | Behavior |
| --- | --- |
| 7 | Unlock the referenced case. |
| 8 | Grant all hash-separated clue IDs atomically. |
| 17 | Wait for all referenced clues to be owned, for the recovered default form only. |
| 34 | Complete the next eligible case stage whose authored advance type is Task. |
| 35 | Hide an authored case without deleting its state. |
| 36 | Wait for an actual completed stage or retained ending path. |

Current quest, world and interaction gates still apply. Effect receipts prevent
duplicate packet delivery or quest rewind from repeating acquisition. A missing
legacy ID leaves the complete action pending and rolls back earlier effects.
Clues/evidence received before a case unlock are retained privately; only an
authored `AutoUnlockCase` flag may reveal a case automatically.

`/unlock all` explicitly unlocks all 28 cases, 221 clues and the evidence entry,
alongside the existing map/menu unlocks. It does not complete case phases,
deductions, stories, rewards or quests. It can restore a hidden owned case.
This is an admin shortcut, not normal official progression.

## Native board operations

The handler supports `CS_CASE_DATA`, clue put/unput/deduce, evidence decryption,
publish, back, reward claim and mark-video-played requests. Inputs must reference
the owned case and actual authored identities. Clue batches are bounded to 128,
reject duplicates and cannot occupy the same nonzero node. Invalid later entries
roll back the whole batch. The full updated native case is sent after mutations.

Automatic stages advance only when their required clues are placed and deduced.
Ambiguous eligible branches remain pending. Task stages cannot be skipped.
First completion grants authored stage clues and begins authored follow-up tasks
once. Multi-ending cases require explicit deduction after their checkpoint;
their earlier placement behavior follows the recovered client rules.

Publication retries return `already_published` without advancing another story.
Rollback/traceback require the actual authored checkpoint and native mode;
an unfinished published ending blocks backtracking. A valid return preserves
ownership, acquisition times, earlier path clues, ending/publication history,
performance flags and earned rewards while releasing branch-specific placements.
This preserves earned state rather than reproducing the client's debug fake-data
reset behavior.

Reward claims require a finished leaf and an authored reward. The economy's
atomic reward receipt commits assets and the case flag consistently. Capacity
or missing-data failure leaves a pending reason, no partial assets and no false
claimed flag. Repeated success receives the native already-claimed error.

## Persistence, checks and diagnostics

`qy_case` stores a bounded native `msg.ProcessingCase` BLOB per role/case, plus
an unlock flag. Hidden cases and first-stage receipts use typed `qy_unlock`
entries. Reads validate authored identities, reachable phases, timestamps,
publication/ending types, duplicate nodes and performance ownership.

The complete Release suite passed 1,829 assertions with a private pre-test
city-save copy. Case scenarios cover native serialization, pre-unlock clues,
duplicate acquisition, evidence/video state, all-case admin unlock, hiding,
deduction branches, authored follow-up tasks, rollback/traceback, reopen and
reward rollback. Region reward checks use a labelled completed-state fixture;
they do not establish playable region-case progression.

JSONL diagnostics include `CASE_UNLOCKED`, `CASE_CLUE_GRANTED`,
`CASE_STAGE_COMPLETED`, `CASE_CHECKPOINT_RESTORED`, `CASE_BRANCH_PENDING`,
`CASE_STAGE_RULE_UNAVAILABLE`, `CASE_OPERATION_REJECTED` and
`CASE_REWARD_PENDING`. Quest pending rows retain exact unresolved action IDs
and reasons. Save copies and detailed runtime logs remain private.

## Remaining gaps

- Five authored stages use advance value 4. No matching enum symbol or behavior
  was recovered, so they remain incomplete rather than being marked successful.
- Client stage 20021060 refers to an unavailable server-stage definition.
- Type-17 clue conditions with explicit mode `2` have unrecovered semantics;
  ordinary ownership cannot silently satisfy them.
- Case 1001 has no server `StartStage`; no root is invented for it.
- Some legacy case/clue IDs are absent from the current tables.
- Evidence Board UI, complete campaign transitions, case cinematics and the
  Mind Palace inspection tutorial still require gameplay verification.

See [the measured coverage report](content-coverage-cases-20261215.json) and
[validation evidence](VALIDATION.md). Definition counts and backend tests are
not a percentage of completed official gameplay.
