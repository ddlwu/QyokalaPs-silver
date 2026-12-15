# Area-transition fixes and remaining UI investigation

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

These changes target client build 1.0.1.1, identified by the executable hash
in the root README. They are backend changes; no official files, adapter
binary or running recording session were replaced during development.

## Leaving an unfinished parallel-world quest

The recording log shows city `100001001001` entering Mind Palace
`212001001001` with native return mode `NO_USE`. The player returned while
quest `91001` was still on step `91001006`. The old backend honored that
mode by omitting the stored city position, which selected the distant city
default instead of the place where the player entered.

The backend now captures a bounded entry transform before leaving the main
world. An early exit with unfinished work in that parallel world restores
that immutable transform. This is an explicit local recovery policy, not a
claim that native `NO_USE` always means position preservation. Normal
`NO_USE` returns still select the default. An authored story spawn or an
explicit native teleport/savepoint retains precedence.

The snapshot survives reconnect and remains pending until a valid matching
location update acknowledges arrival. Stale TCP/UDP coordinates cannot consume
it. Matching coordinates may use an admitted logical subregion of the same
physical world. No quest step is completed by leaving or restoring a position.

Early exits also record permission to resume that exact parallel world while
one of the recorded quests still has active, unfinished work there. This is
not a general map unlock; another world or a finished quest cannot use it.
Legacy three-field return contexts remain readable. Invalid identities and
out-of-bounds persisted coordinates are rejected.

Useful diagnostics are `PARALLEL_RETURN_RECORDED`,
`PARALLEL_RETURN_PREPARED`, `PARALLEL_RETURN_STALE_POSITION_IGNORED` and
`PARALLEL_RETURN_COMPLETED`.

## Exposure initialization and result 100

The same recording contains repeated unsupported
`CS_EXPOSE_GET_MONSTER_LIST` requests. The matching client reader expects a
response containing the requested `subregion`, authored NPC-group identities,
and each group's integer battle weights. It also uses the echoed region to
clear its pending-request state.

The Rust handler returns those native fields from hash-checked metadata in
`exposure.json`. Queries are restricted to the authenticated main world,
including its recorded parallel-world context, and are accepted during
map-ready loading. The handler does not choose replacement battles or return
an empty success for missing data.

The recovered catalog has 14 region mappings and 167 unconditional battle
rules. Eleven of the twelve city subregions have complete pools. City region
`100001004001` references group `30310001`, for which no authored battle rule
was recovered. That region remains gated with an explicit failure and the
correct echoed region. `EXPOSURE_METADATA_UNAVAILABLE` records the missing
group. Other result-100 sources remain separate issues.

This implements exposure-list initialization, not complete open-world monster
spawning, patrol placement, respawning, death settlement or rewards.

## Repeated "maximum length" text

The user reports this after loading into a world or moving between locations.
The screenshot does not establish which widget produced it. A read-only scan
found neither phrase in the latest Lua strings nor the selected English and
popup table payloads.

One candidate is `c_UMG_Region_Unlock_Popup`: its region and case paths can
return before assigning either text binding when the requested table row is
missing. The region-unlock trigger also performs its own validity check, so
that early return alone does not prove the screenshot's cause. The backend
log around the screenshot contains quest-action updates, without a matching
region-unlock response that establishes this path.

The text defect is **unresolved**. No guessed translation, blanket popup
suppression or unverified widget patch is included. The next client-side
check must capture the actual popup class, initialization arguments and
missing localization/table lookup during a reproduction. It must retain the
current no-official-file-write setup.

## Verification

The Release backend suite passed **2,145 assertions with the private saved-city
fixture**. New checks cover the observed early-exit quest state, immutable
entry transforms, interrupted return/re-entry, stale TCP/UDP locations,
logical-region acknowledgement, permission revocation, corrupted saved
coordinates, native exposure serialization, complete city pools, pending
metadata and cross-world rejection.

An exact staged public export restored locked dependencies and passed 2,135
backend assertions without private fixtures, plus 20 synthetic client-tool
assertions. The self-contained candidate started on isolated loopback ports
with schema 11, served HTTP bootstrap and stopped normally. Public-file and
local adapter resource-key exclusion checks passed.

These are backend and serialization checks. The changed return behavior and
exposure initialization still require a new manual gameplay session. The
ongoing recording session continues to use its previous package.
