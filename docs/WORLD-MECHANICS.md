# World environment, vehicles and parallel maps

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

These Rust handlers target the executable identity in the root README. Numeric
metadata and directory evidence are in `world_mechanics.json`; the companion
manifest checks its exact bytes. No resource keys, game payloads or private
save files are included.

## Environment

The recovered configuration specifies a 15x game-time rate: four real seconds
advance one game minute. Alignment and map-entry responses now return the
same persisted clock and a valid native weather value. Clock anchors survive
restart, and an observed timestamp prevents a backward system-clock change
from rewinding time already returned to the client.

Setup accepts native forward-across-midnight values below 2,880 minutes and
normalizes the stored minute to a 24-hour day. Weather IDs 1 through 4 come
from the matching build's enum. A request with weather zero keeps the existing
valid weather; this is an explicit local selection policy. Tracked-task locks
require an actual unfinished tracked task. Manual clock changes cannot bypass
an active lock, and unlock resumes normal progression. Official seasonal
weather schedules and every quest-specific time predicate are not implemented.

## Vehicles

The build contains one vehicle template and three vehicle skins. A supported
`AddVehicleSkin` item creates its owned vehicle instance when necessary and
unlocks the exact authored skin. Native add/skin notifications, ownership
queries, skin selection and unequip are implemented. Selection accepts only
owned instances and compatible owned skins; grants do not silently equip them.
Duplicate grants are idempotent, and a failed later reward rolls back earlier
vehicle changes in the same transaction.

Activity 1001's day-7 skin reward now uses this handler. `/give all` and
`/give all costumes` include supported vehicle skins. The horse-butler bonus
is zero because housing bonus progression is unavailable. Backend ownership
and persistence checks do not establish riding, stamina use or animation
behavior in the game.

## Physical levels and travel

An additional 13 authored story-map destinations have matching installed
IoStore directory entries. Their metadata records the level path, `.umap`
entry, validated directory status and source TOC hash. A directory entry
proves that a package is present, not that all actors or gameplay are ready.
Admission still requires a current authored transition, an eligible unlocked
point or an explicit local admin map unlock. A packaged test map is excluded.

Both the native map gate and the quest authorization gate use the verified
destination set. Mind Palace map `212001001001` previously passed neither
gate. A December 15 local client test logged in, entered city
`100001001001`, followed the authored transition and displayed the protagonist
inside Mind Palace. UDP locations persisted under the new map. Later tutorial
and return behavior remain separate checks.

Entering a parallel map now records its main-world identity and native
return-position mode. `world_map_id` stays tied to that world in map-finish
responses. A return authorizes only that exact recorded world. Native `USE`
retains the world position; `NO_USE` suppresses it until a newly accepted world
location confirms the return. Interrupted entry and interrupted return survive
fresh account/role login. Malformed persisted contexts are rejected without
changing the committed map.

The [area-transition recovery](AREA-TRANSITIONS.md) adds an explicit local
exception for leaving an unfinished parallel-world quest: it restores the
immutable entry transform and permits scoped re-entry while that quest remains
active. Authored story spawns and explicit native travel points keep priority.
This update also implements native exposure-list queries using authored battle
weights, with one missing city pool still gated. The repeated loading-popup
text remains under investigation.

Logical regions may report positions under a subregion ID. They are accepted
only when the authenticated root and reported region have the same world and
physical level, are controllable and are admitted. Different worlds sharing
one level cannot overwrite each other's position. Ignored stale arrival
packets are no longer logged as persisted. Bounded rejection diagnostics
record the exact authenticated and reported map IDs.

The captured tutorial tracking request uses world ID `212`, which has no
`C_WorldData` row. Tracking accepts world IDs belonging to admitted map
definitions as well as authored main-world entries; an unknown ID remains
invalid. During pending travel, a late sync for an already unlocked source
savepoint receives an acknowledgement without replacing the destination's
position or current savepoint. Unlock requests retain their normal validation.

## Validation limits

The complete suite passed 1,764 assertions with a private pre-test city-save
backup, retaining 117 historical exchanges and encrypted TCP/UDP checks.
Vehicle rewards, duplicate protection, failure rollback, reopening, clock
rollover/lock/rollback, real quest authorization, parallel return modes,
interrupted travel and context corruption are covered.

This does not establish complete campaign parity. Case deductions, later
quests, patrol spawn transforms, housing, affinity and other unsupported
systems still need implemented rules and runtime verification. They are not
completed by map admission, a successful query or an admin unlock.
