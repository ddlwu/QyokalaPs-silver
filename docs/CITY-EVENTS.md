# City Events and Agenda

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

Build: 1.0.1.1, identified by the executable hash in the root README.
These Rust handlers use verified numeric metadata in `server/content/events.json`.
`events_manifest.json` records the content and source-table hashes. Neither
game packages nor script keys are distributed.

## City Events

`CS_ACTIVITY_LIST_REQ` now returns 15 authored entries: two sign-in
activities and 13 activities backed by permanent task groups. IDs, types,
sorting, native feature gates and display flags come from this build's
`P_NewActivityTable`. The list previously contained no entries.

Their permanent availability is an explicit **private-server local policy**,
not a recovered official calendar. `events_policy.json` controls the UTC
offset and whether permanent task activities are offered. Timed activity
1021 and entries without supported task/sign-in data are excluded. Unknown
objective predicates never become completed merely by opening the menu.
Existing milestone handlers evaluate actual saved state and grant authored
rewards with durable claim protection.

## Sign-in

Activities 1001 and 1019 contain 14 and 7 authored reward days respectively.
`CS_SIGNIN_ACTIVITY_DATA` supplies the native day state and reward preview;
`CS_SIGNIN_ACTIVITY_REWARD` grants accrued, unclaimed rewards atomically.

The local attendance policy records one day for each newly observed calendar
date at UTC+7 by default. Absent dates do not accrue catch-up days. Reading
the menu records attendance but does not grant items. `is_signed_in` denotes
accrued attendance; `has_claimed` denotes a committed reward receipt. Retried
claims cannot grant the same day twice. Clock rollback cannot accrue days.

An already-owned character converts into **one** of its build-authored
awakening items. That amount is a local policy, not a recovered official
conversion rate. A failed grant rolls back every asset and receipt from
that claim. `SIGNIN_REWARD_COMPLETED` and `SIGNIN_REWARD_REJECTED` identify
the activity, result and failure reason without recording account secrets.

Activity 1001 day 7 grants vehicle skin item 22300002 (`AddVehicleSkin`).
The vehicle handler now creates the owned vehicle instance and unlocks its
authored skin. Accumulated claims including this day pass reward, rollback
and retry checks; riding and selection still need live validation.
Activity 1019 has ticket-only rewards. See [vehicles](WORLD-MECHANICS.md).

Attendance is stored in bounded per-role `local_feature_setting` records;
claimed days use `qy_unlock` kinds `signin_<activity>`. Schema 7 adds vehicle
instances; older objective and sign-in state is preserved.

## Agenda and Abyss

`CS_REQ_ABYSS_INFO` now returns `SC_RES_ABYSS_INFO` with a non-null native
`abyss_data` structure instead of the unavailable result 100. It contains
three authored Abyss definitions and all 24 layer indices. An unplayed
profile has zero stars, no completed rooms, no finish times and no active
challenge snapshot.

The authored seasonal date strings are interpreted at the explicitly
configured local UTC offset. The official scheduling timezone and unlock
condition behavior have not been verified. This is a local preview policy,
not a promise of official event availability.

Challenge entry, combat settlement, star awards and daily mission generation
remain unavailable. The server must receive verified encounter data and
implement authoritative progression before those operations can succeed.
Opening the menu does not create victories, activate a challenge or grant
its rewards.

## Validation and rollout

`EventMenuChecks.cs` checks actual application dispatch, reward amounts,
attendance boundaries, clock rollback, duplicate conversion, retries,
database reopening and rollback on an unsupported reward. It also checks
native Abyss snapshots and seasonal availability under the local clock.

Build and run the normal suite:

```powershell
cargo test --workspace --locked
.\target\release\qyokala-server.exe --data server --audit-content
```

These are backend tests. The current user's running game/server session is
left intact while the replacement package is built. Deploy only after a
normal backend shutdown and retain a database backup. A manual game check
must still confirm the three menu layouts, claim refresh and Revelation
animation flow. The update does not modify official game files.
