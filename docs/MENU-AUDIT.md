# Main-menu backend audit

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

This audit covers the 17 tiles in the supplied main-menu screenshot and six
utility actions. Native jump IDs and destination groups are checked against
the metadata for client build **1.0.1.1**. Partners opens the saved team menu
(`MainMenu_TeamShow`); Argent Port opens shop `302`. Neither mapping is inferred
from the English label alone.

**This is a backend audit, not a completed game UI test.** Later runtime checks
use labelled save copies. Individual menu UI results are recorded separately
in [validation evidence](VALIDATION.md); unknown systems are not marked complete.

## Coverage of every screenshot tile

| Menu | Backend behavior | Remaining work |
| --- | --- | --- |
| City Events | Fifteen authored entries under local availability; persistent sign-in attendance and supported milestone rewards, including the day-7 vehicle skin. | Official calendars, timed resets and unknown objective predicates. See [City Events](CITY-EVENTS.md). |
| Agenda | Native Abyss preview with three definitions and 24 unplayed layers, plus existing dungeon snapshots. | Challenge combat, star settlement, daily mission generation and full dungeon progression. |
| Characters | Owned characters, growth, equipment, costumes, talents, constellations and [Motive progression](DUPLICATES.md): Amplify, matching-copy refinement, breakthrough/skin and base-card decomposition. | Verify individual gameplay effects and UI flows; developed-card settlement and equipment progression remain incomplete. |
| Partners | Saved teams, names and member changes. | User verification of this menu in the staged build. |
| City Affairs | Empty intel-center initialization. | Intel acquisition, risk, income and progression. |
| Inventory | Native stacks, currencies, gear instances, gems and supported item use. | Buffs, expiration and unrecovered automatic effects. |
| Commissions | Authored quest snapshots, tracking and implemented actions, including [quest continuation](QUEST-CONTINUATION.md) and [affinity gifting](AFFINITY.md). | 10 unknown server action types, unrecovered parameter modes, later NPC/encounter state and campaign verification. |
| Phase Plan | **New:** all 52 targets and 8 stages, supported objective evaluation, durable completion and one-time rewards. | Unknown event predicates and official stage-unlock rules. |
| Store | **New:** 42 authored item/gift products, five tab responses, exact static game-currency purchases. | Timed stock, resets, unknown requirements, discounts and real-money orders. |
| Revelation | Seven banners with configurable, explicitly non-official local weights/costs/pity/conversions; atomic draws, history and a durable full-stack duplicate-reward reserve. Native analytics IDs permit repeated paid requests. | Manual animation/UI verification, reserve notices and official probability/overflow parity. See [Revelation](GACHA.md). |
| Map | Position persistence, native teleport/savepoint travel, validated activation, region ownership snapshots, early parallel-world exit recovery and admin map unlocks; see [fast travel](FAST-TRAVEL.md) and [area transitions](AREA-TRANSITIONS.md). Exposure queries supply eleven complete city battle pools. | One missing exposure pool, dynamic exploration targets/rewards, unavailable physical levels, full monster state and repeated loading-popup text. |
| Acquaintances | Real owned native instances, gifts below the unresolved return threshold, level rewards, quest quotas and unlocked read state. | Gameplay verification, return gifts/efficiency, appointments, assistants and memoir progression. See [AFFINITY.md](AFFINITY.md). |
| Detective Talents | Both native trees, 45 nodes / 78 levels, authored prerequisites, unlocks, point/item/coin costs and atomic persistence. See [world skills](WORLD-SKILLS.md). | Official point earning, gameplay effects and complete UI verification. Explicit local admin funding is separate. |
| Property | Empty house initialization; furniture inventory already exists. | Acquisition, income, residents, placement effects and property tasks. |
| Argent Port | Shop 302 routing and supported static shop exchanges. | Timed stock and unknown purchase prerequisites. |
| Evidence Board | 28 cases, 221 clues, native placement/deduction, task stages, publication, backtracking, performance flags and atomic rewards. See [cases](CASES.md). | Unknown stage advance type 4, one unmatched client stage, clue-condition mode 2 and full story/UI verification. |
| Sparrow Mail | Empty story-letter initialization. | Authored delivery triggers, replies, attachments and quest dependencies. |

Utility actions: Mail has local empty-mailbox initialization; Notices serves
the local announcement page; Settings has validated SQLite-backed reads and
writes. Camera, Exit and Unstuck were not invoked during the user's gameplay.
An empty initialization response establishes protocol compatibility only.

## New transaction and progression behavior

Phase Plan and achievements evaluate supported conditions from actual saved
state: character/motive level thresholds, player/world level, owned characters,
known savepoints, supported story steps/tasks and rookie-guide state. Unknown
predicates remain unfinished. The backend does not infer kills, dungeon clears,
property ownership or historical purchases from unrelated item balances.

Completion is monotonic in `qy_objective_progress`. A finish timestamp records
when this backend first observes completion; it does not claim to recover an
official historical timestamp. Schema **6** adds this table transactionally.
Claims use exact authored rewards and persistent claim markers; retries do not
duplicate assets. Achievement retry responses acknowledge already-claimed IDs
so a client can repair its reward flags after a lost response.

Phase Plan stage unlocking uses an explicit **local policy**: the first stage
is open; a later stage requires every goal in the preceding stage. Official
unlock rules are absent from the recovered payload. Some unknown conditions
therefore still prevent later stages from opening; they are not auto-completed.

After the client requests a Phase Plan or achievement snapshot, state-changing
application requests emit native progress notifications for changed entries.
Unchanged actions do not resend progress. This runs after quest/map settlement;
it does not poll objectives on every position update or on unchanged queries.
Claim notifications and subsequent query snapshots use the same persisted data.

Store prices, currencies, product quantities, limits and requirements come from
the build's tables. Purchases validate the native tab/product relationship,
balance, supported effects and item capacity in one transaction. A failure
rolls back costs, rewards, audit rows and purchase counters. The local per-request
bound is 1,000 when no smaller limit is authored. Each successful purchase
request is a new purchase: the native request has no action receipt identifier.

Timed/reset stock, unsupported requirements, nonzero discount policies and
real-money products are listed with `system_disable=true`. No external order is
created. The local recharge catalog returns an empty list. Listing a product
does not establish that its purchase path is implemented.

## Reproduce the audit

```powershell
cargo test --workspace --locked
.\target\release\qyokala-server.exe --data server --audit-content
```

The per-menu JSON is a historical snapshot; the Rust content audit prints to standard output and does not regenerate it. The [latest generated audit](menu-audit-world-skills-20261215.json)
lists all native jump mappings, command names, remaining work and untested UI
status. `server/content/menus_manifest.json` records payload/schema/source
hashes; the server verifies the content bundle before opening listeners.
No keys, decrypted client scripts, private saves or original archives are
required by the public backend.

The new checks exercise native request encoding/decoding, exact Store costs,
insufficient funds, item-cap rollback, claim retries, objective notifications,
reopening, database integrity and initialization chains for the screenshot's
menus. These checks do not prove that every visual panel renders correctly.
See [validation evidence](VALIDATION.md) for the exact Release run and staged
package checks.
