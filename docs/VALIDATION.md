# Validation evidence

> Historical validation archive for the predecessor backend. Its source and test commands are available only in [Git history](https://github.com/qyokala-dev/QyokalaPs-silver/tree/f20ab4f). Current Rust checks, counts and limitations are in [RUST-VALIDATION.md](RUST-VALIDATION.md); use [RUNNING.md](RUNNING.md) for supported commands.

## Duplicate Motives, breakthrough and decomposition — December 15, 2026

The Release suite passed **2,269 assertions with the private saved-city
fixture**. The new checks cover locked/equipped/foreign duplicate materials,
self/duplicate IDs, refined-source tier contribution, unused sources after the
cap, target-lock preservation, real equipped-attribute changes, subsequent
Amplify, all seven breakthroughs on a controlled target, authored costs and
world limits, final skin selection, native errors and SQLite reopening.

Forced target-write failures restore consumed duplicates or paid breakthrough
materials, coins and audits. Decomposition checks protect souvenirs, rarity-5
and developed cards, reject repeated IDs, verify exact local-policy refunds,
and restore source cards when output inventory is full. Generic attribute
profiles cannot authorize impossible souvenir breakthrough states.

The numeric catalog now includes 30,624 profiles produced offline by the
matching client functions for all 72 Motives at 87 level/break combinations
and supported refinement tiers. Source/output hashes are retained. Client
affix references do not establish complete combat effect support. See
[duplicates](DUPLICATES.md) for local settlement policy and remaining systems.

These are backend/native serialization checks. Manual refinement, breakthrough
animations, decomposition UI and later item/quest feature chains remain
unverified. No official file writes, UAC or game-input automation were used.

The exact staged public export restored locked dependencies and passed
**2,259 backend assertions without private fixtures** and **20 synthetic
client-preparation assertions**. Its 287-file index excluded Python, private
runtime files and the local adapter resource key. The self-contained candidate
served bootstrap on isolated loopback ports with schema 12 and stopped normally.

## Motive Amplify and full-stack gacha — December 15, 2026

The Release suite passed **2,227 assertions with the private saved-city
fixture**. Amplify checks compare twelve independently executed client
calculations, cover every authored rarity/break cap, native equipped growth,
material-card ownership/locks/souvenirs, invalid saved states, exact costs,
refunds, forced-write rollback and SQLite reopening. The loader checks 6,264
matching-client numeric Motive attribute profiles at refinement 1. See
[Amplify](MOTIVE-AMPLIFY.md) for the explicitly local refund policy and the
remaining breakthrough/refinement/decomposition gates.

Gacha checks reproduce full 999/999 awakening stacks and retain excess
duplicate rewards in a durable local reserve. They verify actual delivery,
bot queries, capacity errors, forced ten-pull rollback and reopening. Native
analytics `action_id` is no longer treated as a unique transaction token:
tests exercise separate paid requests with the same ID across banners and
sizes, including a colliding legacy receipt whose bytes remain unchanged.
Encrypted transport continues to reject replayed packets.

A consistent read-only snapshot of the recording save contained 18 full
duplicate-conversion stacks for banner 2002. A C# harness replayed the
observed pool, ten-pull and analytics ID on a separate migrated copy, using
deterministic reward selection. It returned result 0, spent ten tickets
(989 to 979), retained the existing 999 awakening items, and reserved ten
additional items. This is a controlled backend replay, not a live UI test.

The recording backend, client and adapter were left running on their existing
package. The live save was neither migrated nor used as a test destination.
Manual Amplify, gacha animations and reserve notices await a new session.

Migration from the schema-10 recording snapshot to schema 12 added four
tables (three existing affinity tables and the new gacha reserve). All **55
previous tables had zero row differences**, and SQLite `quick_check` returned
`ok`. The self-contained candidate reached `SERVER_READY` on isolated
loopback ports with schema 12, served HTTP bootstrap and stopped normally.

The exact staged public export restored locked dependencies and passed
**2,217 backend assertions without private fixtures**, plus **20 C# client
preparation assertions with synthetic fixtures**. Its 284-file index excludes
Python, saves, runtime payloads and the local adapter's resource key. The
published source is independent of private research scripts and fixtures.

## Parallel-world exit and exposure queries — December 15, 2026

The Release suite passed **2,145 assertions with the private saved-city
fixture**. Regression checks reproduce the recording's unfinished Mind Palace
quest and native `NO_USE` return, retain its entry transform through reconnect,
reject stale TCP/UDP coordinates and validate scoped re-entry. Existing normal
return modes, story transitions and native point selection remain covered.

Exposure tests serialize the native response, retain exact authored integer
weights and region identity, admit loading-time requests, and reject invalid
worlds. Eleven city regions are complete; one references missing NPC group
`30310001` and remains gated. The repeated "maximum length" text is not fixed
or counted as a passing UI check. See [area transitions](AREA-TRANSITIONS.md).

Development used separate test databases. The live recording backend, game,
connection DLL and schema-10 save were left running unchanged. These results
do not claim manual gameplay verification of this candidate.

The exact staged public export restored locked dependencies and passed
**2,135 backend assertions without private fixtures** and **20 C# client
preparation assertions with synthetic fixtures**. The self-contained candidate
reached `SERVER_READY` with schema 11 on isolated loopback ports and stopped
normally. The public index contained 275 files, no prohibited runtime artifacts
or Python files, and no match for the resource key used by this local adapter
configuration. No candidate was deployed into the recording session.

## Native affinity and gift tutorial — December 15, 2026

The Release suite passed **2,098 assertions with the private saved-city
fixture**. Native affinity data covers 19 acquaintances, 27 gifts and 190
authored levels. Actual gifting, fixed rewards, ordinary/quest quota isolation,
UTC reset/rollback, unlocked reads, saved-state provenance and reopening are
tested. Dedicated quota is prepared before the guide without completing it;
only a real gift and later guide acknowledgement advance quest `41012`.

Coverage now reports **27 handled server types and 10 pending types**, with
24 derived mappings awaiting gameplay verification. Type 23 has 219 raw
definitions but only two are referenced by actual steps; the audit exports
`referenced_actions` to distinguish these from unused metadata.

The user's separate recording session ran the preserved schema-10 package.
Its log showed successful gameplay requests and explicit result-100 responses
for the unimplemented `CS_EXPOSE_GET_MONSTER_LIST`. No recording-session
restart, live schema migration, UI control or official file write was used
for this development change. See [AFFINITY.md](AFFINITY.md) for remaining gates.

The self-contained package reached `SERVER_READY` on isolated ports with
schema 11. Migration of a consistent schema-10 recording-save snapshot added
exactly three affinity tables; **all 54 previous tables had zero row
differences**, and SQLite `quick_check` returned `ok`. The live recording save
was not migrated or replaced.

The exact staged public export restored locked dependencies and passed
**2,088 backend assertions without private fixtures** and **20 C# client
preparation assertions using synthetic fixtures**. The public staged-file
allowlist and resource-key exclusion checks passed. Neither the active game
process nor its connection DLL was replaced during those checks.

## Quest continuation — December 15, 2026

The full Release suite passed **2,044 assertions with the private city-save
backup**. Ten additional derived server-action mappings cover 127 authored
rows. The content audit records **25 handled types and 12 gated types**;
all 22 derived mappings retain `runtime_verified: false`.

New checks serialize native map entry from its actual authored source world,
verify rotation in `SC_MAP_READY_NTF` and position in `SC_FIN_ENTER_MAP`, reject
stale TCP/UDP coordinates, retain admitted spawns across reopening, and verify
explicit savepoint precedence. Letter checks cover read/reply predicates,
wrong templates, unrequested items, cost rollback, repeat-safe fixed rewards,
quest reply events and malformed saved state. Restriction checks retain
independent quest owners and send complete native function lists.

The latest recovered quest tables exactly match all five quest namespaces in
the published catalog. New letter metadata contains 119 letters and 70 options,
with source and raw output hashes. Schema 10 adds three tables without
rewriting official resources. No live gameplay check is claimed for these
derived mappings. See [quest continuation](QUEST-CONTINUATION.md) for the
unresolved types and their specific evidence requirements.

The exact staged public export restored locked dependencies and passed
**2,034 backend assertions without private fixtures**, plus **20 C# client
preparation assertions with synthetic fixtures**. The self-contained Windows
package started and stopped normally on isolated loopback ports with schema 10.
The staged-file allowlist and resource-key exclusion checks passed.

## World skill upgrades — December 15, 2026

The full Release suite passed **1,922 assertions** with the private pre-test
city-save backup. Every one of the 78 authored node levels was upgraded with
exact remaining points and item/native-money cost checks. Tests include OR
prerequisites with the alternate branch untrained, separate unlock conditions,
native errors, level caps, bot point funding, corrupt identities and reopen.
A deliberately failing node-write trigger after cost spending restores the
point balance, items, wallet, level and asset audit. See [world skills](WORLD-SKILLS.md).

A labelled private UI fixture paid the real costs for nodes 1 and 1001 at
level 1. Normal-token game PID 31244 logged into the schema-9 backend and
displayed the city. Its native request received both trees, those two levels
and 19 remaining points in tree 1. This proves the current native query path;
it does not establish gameplay effects or a successful UI upgrade click.
No original profile was granted these test levels or points.
The exact staged public export restored locked dependencies and passed
**1,912 backend assertions without private fixtures**, plus **20 C# client
preparation assertions**. Its staged-file scan found no matching local resource
keys, private runtime artifacts or Python files. Menu navigation remained
unreliable through Computer Use, including the temporary 60 FPS private-profile
experiment; its previous settings were restored after the test game closed.

## Native cases and deduction — December 15, 2026

The complete Release suite passed **1,829 assertions** with the private
pre-test city-save backup. New checks cover current-build case serialization,
28-case/221-clue admin ownership, hidden-case restoration, pre-unlock clues,
evidence decryption, performance flags, exact multi-clue quest actions,
transaction rollback, publication, both native backtracking modes, ending
history, follow-up tasks, corruption rejection and atomic reward claims.
Region rewards use a labelled completed-state fixture, not a claim that the
unrecovered region-stage rule has been implemented. See [cases](CASES.md).

A schema-8 package ran against a verified save copy without Windows elevation.
Normal-token game PID 28300 authenticated and resumed map 212001001001;
the player and "Examine the case files" objective were visible. Its case list
was legitimately empty at this earlier story step. UI navigation did not
respond consistently, and the persistent malformed maximum-length toast
remained visible. This does not establish tutorial or Evidence Board success.

The new content audit reports 15 handled server action types and 22 pending
types; 12 derived mappings still await gameplay verification. Missing legacy
IDs, explicit clue-condition mode 2 and case-stage advance type 4 remain gated.
No official payload or resource archive was changed or copied.

The exact staged public export restored locked dependencies and passed
**1,819 backend assertions without private fixtures**, plus **20 C# client
preparation assertions using synthetic fixtures**. A separate labelled admin
UI save retained inactive quest progress and unlocked actual case/clue ownership.
Normal-token game PID 30104 displayed the city; its native `SC_CASE_DATA`
response contained all 28 cases. Keyboard/menu input from Computer Use remained
inconsistent, so case-board navigation and later cinematics are not claimed.
The malformed toast seen in Mind Palace was absent in this city view; its root
cause has not yet been established. Both test sessions were closed normally.

## World mechanics and private SDK root — December 15, 2026

The complete Release suite passed **1,764 assertions** with a private city-save
backup, including the retained 117 historical exchanges, encrypted TCP/UDP and
SQLite reopen checks. New checks cover the authored 15x world clock, weather,
midnight rollover, tracked locks, rollback protection, vehicle ownership,
skin selection, duplicate grants and reward-transaction rollback. Activity
1001's day-7 reward now succeeds through the actual vehicle handler.

Map checks cover logical-region positions, rejection of different worlds that
share a level, verified Mind Palace admission, interrupted parallel entry,
interrupted return, native USE/NO_USE return-position modes and rejection of
corrupted persisted return context. See [world mechanics](WORLD-MECHANICS.md).

The C++ adapter passed all five native CTest checks after expanding private
SDK routing to its complete user-data root. A new atomic-save test creates,
writes, renames and deletes a temporary SDK file while confirming the original
locations are untouched. This required no Windows permission/ACL changes.

With the rebuilt DLL, normal-token client PID 10576 authenticated against C#,
loaded city map 100001001001 and followed the authored quest into Mind Palace
212001001001. The protagonist and physical map were visible, and the server
persisted UDP locations there. Tracking error 207 and later tutorial progress
were recorded for follow-up; this is not a complete-quest or return-UI claim.
The original save remains intact, and testing uses a verified SQLite copy.

Follow-up normal-token PID 20032 resumed Mind Palace with the tracking fix.
The captured request for task 91001 and world 212 received result zero, and
the HUD displayed "Examine the case files". No complete tutorial or return UI
success is claimed. SQLite WAL checks additionally retain an open read-only
snapshot while gameplay commits and verify a backup containing those commits.
`APPLICATION_SLOW` records bounded diagnostics for requests taking at least
one second, without dumping authentication data.

The exported staged public tree restored locked dependencies and passed
**1,754 assertions** without private save fixtures. Its resource metadata
hashes validated after Git checkout. A staged-file scan found no matching
local resource-key values, private runtime artifacts or Python files.

The current content audit reports 2,945 grantable definitions, 540 gated
definitions and 28 pending server action types. These are measured backend
definition counts, not a percentage of finished official gameplay. No official
game payload was patched and no resource archive was copied for these tests.

## City Events, Agenda and local Revelation — December 15, 2026

The complete Release suite passed **1,717 assertions** with the private
pre-test city-save backup. The 117 historical exchanges remain unchanged;
the runner explicitly reviews their former empty activity list against
the newly offered, authored entries and documented local policy.

New checks cover 15 City Events entries, 21 sign-in day definitions,
attendance at the configured UTC+7 boundary, clock rollback, absent dates,
exact authored rewards, local character-duplicate conversion, retry
protection, persistence and rollback when a vehicle-skin reward is unsupported.
Abyss preview tests validate all three definitions and 24 unplayed layers,
without fabricated wins, room times, stars or rewards.

The explicitly authorized private-server Revelation profile validates all
seven banners and exact integer base weights of 1% SSR, 9% SR and 90% R.
Every banner completes a ten-pull and retries its persisted action receipt
without spending or granting twice. Insufficient-ticket failure, startup
profile selection and `--no-gacha` are checked. Existing synthetic checks
continue to cover guarantee boundaries, expiry, caps, rollback and claims.

Real encrypted TCP checks query City Events, native Abyss info and all seven
local Revelation banners after authenticated cross-gate reconnect, then
verify that normal gameplay queries and UDP location sync still work.
The full suite retains 400 native response contracts and 106 valid empty
initialization chains. These are backend checks, not in-game UI validation.

The active user's server/game session was left running while this package
was built. No official game files were changed and no UAC was requested.
Manual menu, sign-in refresh and gacha animation verification is pending
after a controlled backend restart. Abyss combat and activity 1001 day 7's
vehicle-skin reward remain explicitly unsupported. See [City Events](CITY-EVENTS.md)
and [local Revelation rules](GACHA.md).

The self-contained `win-x64` package also started with a new temporary
SQLite database on isolated gateway/HTTP ports 32914/32980. It logged one
`SERVER_READY` with seven configured local pools and the rules-file SHA-256,
then one `SERVER_STOPPED` at its configured five-second limit. The original
game, connector and backend PIDs remained running throughout this check.

Before publication, an exported staged Git tree was restored with
`dotnet restore --locked-mode` and passed **1,707 assertions** without any
private save fixture. Git attributes preserve raw JSON bytes under
`server/content`: automatic line-ending normalization would otherwise
invalidate the recorded content hashes in a fresh checkout. The exported
source passes the same native transport and SQLite regression suite.

## Werewolf handoff, native fast travel and full map admin unlock — December 15, 2026

The complete Release suite passed **1,667 assertions** with the latest private
save backup. Coverage includes 117 historical exchanges, encrypted TCP/UDP,
400 native status contracts, 106 valid parameterless query chains, and the
new [fast-travel checks](FAST-TRAVEL.md). The Release server build reported
zero warnings and zero errors.

New checks validate authored teleport activation radii, all 92 teleport/240
savepoint records, 63 eligible map IDs, 20 subregion ownership records, declared
parent-region snapshots, unchanged quest/assets during `/unlock all`, repeated
unlock notifications, native point birth modes and selectors, same-map checks,
cross-subregion travel, loading retries, interrupted point travel, malformed
stored selectors and delayed pre-teleport UDP positions. Cross-world defaults
cannot bypass story access without the explicit admin unlock.

A separate simulation upgraded a disposable copy of the actual affected save.
At native map-ready, position changed from `(15853,71669,36771)` to its retained
street position `(154767,39095,32214)` with `ENM_BORN_POSITION`. The log recorded
one `MAP_LEGACY_STORY_POSITION_REPAIRED` event. The original backup remained
hash-identical. Tests also verify that handled handoffs cannot repeatedly
relocate a player and that later/away-from-default saves are not moved.

Historical fixtures are retained unchanged. Their old empty teleport snapshots
have explicit expectations for the native default points recovered from this
build. This correction is checked independently against the world-filtered
metadata, alongside the existing economy/battle corrections.

No live game input, restart, official-file edit or active-save migration was
performed. The user's running server remains the earlier package; the new
source and package await deployment and manual game verification. Other gated
systems may still return native nonzero results; successful protocol checks
are not proof of full official gameplay parity.

The self-contained package `fast-travel-20261215-001829` started with schema 6
on isolated gate/HTTP ports **32614/32680**, served bootstrap and the notice
route with HTTP 200, passed the packaged menu audit with matching source/data
hashes, reported `quick_check=ok`, and shut down normally. Its managed server
assembly SHA-256 is
`e597af5a794ae1990cd4be69be04da7559865c1d917653baecefc689d778400b`.
The active server assembly and game process remained unchanged.

## Main-menu backend audit and schema 6 — December 14, 2026

The complete Release suite passed **1,630 assertions**, including the private
city-save compatibility check, 117 historical exchanges, encrypted TCP/UDP,
400 native status contracts and 106 valid empty-query chains. The source save
backup remained hash-identical. Its interrupted battle step legitimately
recovers to its authored failure checkpoint; the compatibility check verifies
that exact destination rather than requiring a stale in-battle step to remain.

The [menu audit](MENU-AUDIT.md) checks all 17 screenshot tiles against actual
native jumps and lists six utility entries separately. New tests cover the
52 Phase Plan goals, 8 stages, 265 achievements, 21 groups, 42 Store products,
45 world-skill nodes and native query chains. Unknown predicates, timed stock,
real-money purchases and missing world-skill effects remain gated.

Store tests verify exact costs and rewards, insufficient-funds rejection,
cross-category/bounds rejection, and item-cap rollback after a debit, including
the purchase ledger and asset audit. Claims are tested for duplicate protection,
durable timestamps, reopening, and acknowledgement of already-claimed IDs.
Native objective notifications follow actual character growth after a snapshot
and remain silent when a repeated action does not change the objectives.

The current game session and schema-5 live save were left running unchanged.
Only disposable databases were upgraded to schema 6. No game input, restart,
official-file edits or active-save edits were performed for this audit. New
menu rendering and gameplay behavior still require the user's testing after
the staged server is deployed.

The self-contained Windows publish `menu-backend-20261214-235208` reached
`SERVER_READY` with schema 6 on isolated gate/HTTP ports **32514/32580**.
Bootstrap returned HTTP 200 with `ReqResult=OK`; the version-prefixed notice
route returned HTTP 200, UTF-8 HTML and `Cache-Control: no-store`. The packaged
menu audit resolved all 17 main-menu jumps. The isolated database reported
`quick_check=ok`, and the bounded server run shut down normally. This package
was not deployed to the user's active game.

## Activity-menu waits and response-chain audit — December 14, 2026

The Release run passed **1,585 assertions**, including 117 historical
exchanges, all 400 resolvable native status-response contracts, and 106 valid
parameterless request chains through entered-world application sessions.
The exact stalled Abyss request received `SC_RES_ABYSS_INFO` with an explicit
unavailable result over encrypted TCP; the following party query and UDP
position update succeeded. Chained probes preserved quests and currency.
The private city-save source remained unchanged. No game input was sent.

The published package reached readiness on isolated ports 32414/32480 and
served its advertised announcement page with HTTP 200, UTF-8 HTML, and
no-store caching. [Response-flow details](RESPONSE-FLOWS.md) and the
[generated native contract audit](response-contract-audit-20261214.json)
document routing evidence and unresolved special contracts. In-game menu
cancellation and gameplay still require the user's verification.

## Tutorial, authenticated reconnect, and pending story action — December 14, 2026

The Release validation run passed **1,041 assertions** with the captured
city-save backup, including the complete bundled suite and 117 historical
exchanges. New checks cover repeated graphic-guide IDs through the full
dispatcher, authored rewards and duplicate claims, persisted guide state,
token expiry/capacity, encrypted cross-gate TCP resumption without repeated
login, replacement of an active socket, fresh UDP keys/sequence zero, and
rejection of unknown tokens. The actual save copy recovered action
`1100100100` during native map entry and advanced to step `11001002` while
preserving the roster, team, and positions. Its source backup was unchanged.

The published package reached HTTP readiness on isolated ports 32314/32380.
After deployment, the real client returned to city `211001001001`. At
22:57:39 WIB the backend completed action `1100100100`; read-only status
showed step `11001002` with no pending actions. At 22:57:54 and 22:57:55,
native requests for graphic guides `200195` and `200190` received result 0
and read state 1, without a backend exception. Gameplay input was left to
the user. The client still received result 100 for unsupported monster
patrol/exposure queries; those are separate from the repaired tutorial
dispatch. In-game resumption and the following story scene remain for the
user to verify.
See [implementation and test scope](SESSION-REPAIR.md). The earlier passive
observation section below describes the original failing package.

## Passive gameplay observation and tutorial dispatch — December 14, 2026

The city session reached map `211001001001`, accepted savepoint `1010001`,
and visibly allowed the user to run through the plaza. Passive observation
then caught `CS_REQ_READ_GUIDE` disconnecting the session at 22:27:02 WIB
and again at 22:28:36 WIB. `RookieGuides.Handle` inspected the unrelated
packet's repeated `guide_id` as a scalar before checking its command name.
The handler now checks its command allowlist first. The Release test run
passed **998 assertions**, including two regressions for unrelated request
field shapes. This source correction has not been deployed to the running
session or verified in the game.

Graphic-guide read persistence/rewards remain unimplemented. After each
disconnect, authenticated session-resumption attempts were rejected with
`Unsupported ClientFinished`; the handshake was not weakened or changed.
The active save also retains quest action `1100100100` pending because its
character is already owned and no duplicate-conversion policy is recovered.
Monster patrol/exposure queries returned nonzero results because authored
position/refresh data is missing. Process liveness and successful map entry
do not establish that these features work. No game input, session restart,
official-file edits, or live-save edits were performed during observation.

## Gameplay systems, schema 5, and gated gacha — December 14, 2026

The .NET Release solution built with zero warnings/errors and the complete
bundled suite passed **996 assertions**. A focused economy/system run with
a city-save backup passed **451 assertions**, including native map entry,
all bulk grants on a disposable upgraded copy, and unchanged team, quest
steps and positions. The source backup remained hash-identical. A fresh
online backup of the active save passed the same 451 checks. No game input
was sent and the active backend was not replaced.

Coverage now includes ordinary saved teams and member switches, UTF-8 team
names, exact talent/constellation costs, combined trait attributes, costume
and weapon-skin selection, savepoint world/proximity validation and login
snapshots, selected-reward boxes, stamina caps/recovery/partial intervals,
static shop cart rollback, and permanent activity milestone claims.

The gacha tests use explicitly synthetic weights, guarantees, conversion
amounts, schedules and limits. They exercise weighted boundaries, SR/SSR/
featured guarantees, single/ten-pull costs, shared currency aliases,
duplicate character conversion, idempotent action receipts, rebate and
self-selection claims, history, daily reset and database reopen. A synthetic
database trigger fails the second roll of a ten-pull: all prior costs,
characters, conversions, counters, audits and receipts roll back. A retry
with the same action succeeds. Version-prefixed history HTTP routes and HTML
encoding also pass. These checks do not establish official rates or live
animations. All seven distributed pool IDs remain unavailable without a
complete operator-provided rule file.

The new [content audit](content-coverage-systems-20261214.json) identifies
2,941 grantable and 544 gated item definitions, 240 authored savepoints,
126 constellation definitions, and 313 patrol cluster IDs with zero supplied
position/rotation pairs. Twenty-eight quest action types remain unimplemented.
The backend explicitly reports unavailable patrol rules instead of returning
an empty success that could be mistaken for functioning spawning.

Historical request fixtures now have explicit corrections for previously
empty talent/constellation/feature/energy responses and invalid shop/patrol
successes. Separate feature tests check the new behavior; the old fixture
bytes are not rewritten to manufacture equivalence.

A separate self-contained Windows package was published. User-facing scope,
the manual test sequence and exact missing inputs are in
[GAMEPLAY-SYSTEMS.md](GAMEPLAY-SYSTEMS.md) and [GACHA.md](GACHA.md).

That package reached `SERVER_READY` on isolated TCP/UDP port 32214 and HTTP
port 32280. The readiness check and both history routes returned success;
the JSON endpoint returned `Cache-Control: no-store` and an empty record
list for the new temporary database. Prepared package content hashes match
the current source metadata. This is startup/HTTP evidence, not gameplay.

## Category bulk grants and costume persistence — December 14, 2026

The C# Release build succeeded with zero warnings/errors. The focused economy
run passed **327 assertions**; the complete bundled server run passed **879**,
including the 117 historical exchanges. A self-contained `win-x64` package
was published into a separate directory.

The published executable reached `SERVER_READY` on separate TCP/UDP port
32114 and HTTP port 32180, answered the readiness endpoint, stopped normally
with exit code zero, and returned SQLite `quick_check=ok` on its temporary
database. A new online backup of the active city save was tested separately:
**337 focused assertions** passed, including full bulk grants on another copy
of that backup, retry idempotency, and preservation of its team, quests, and
positions. The input backup remained hash-identical; the active save was
only read for backup and was not granted items by these checks.

Actual protobuf chat requests exercise `/give all` and the `characters`,
`weapons`, `currency`, and `costumes` categories. Checks establish ownership
of all 21 authored character unlocks, 1,455 equipment templates, 72 motive
templates, 14 currencies with shared aliases, and both supported costume
unlock items. They also cover existing higher balances, malformed numeric
arguments, bounded notifications, preserved instance IDs, repeated command
idempotency, costume selection after reopening SQLite, and unchanged team,
map, and quest progress. A synthetic SQLite trigger fails a bulk operation
after earlier currency updates; the transaction rolls back all changes and
audit records, and a retry succeeds after the trigger is removed.

The one-million currency target and 999-material target are local admin
policies, not official rewards. Category `weapons` is a convenience group
for native equipment and motives. Nine other character templates lack
authored unlock items and are not presented as playable unlocks.

These checks do not establish visible UI, costume rendering, or combat.
The active game and its older backend were not restarted or controlled for
this validation; the new commands need the updated backend on the next
session. Historical evidence below describes earlier checkpoints.

## C# preparation tools and publication checks — December 14, 2026

The complete solution restored in locked mode and built in Release. The
public, self-contained server suite passed **813 assertions**, including the
117 historical exchanges. The optional private fixtures/save-copy checks
reported below are not needed to run those bundled tests.

Both former preparation scripts have been replaced by
`src/Qyokala.ClientTools`, a C# console project using only .NET base class
libraries. Its independent suite passed **20 synthetic assertions**. Local
read-only verification checked the 79-archive template, then hashed all
**695 installed PAKs** and validated coverage for **579 dynamic key GUIDs**.
Generated manifest and key rows matched the previously prepared package,
including ordering. No game payload was copied and the active game session
was not restarted. This verifies preparation compatibility, not decryption
of every asset or gameplay correctness.

The native Release build succeeded and all **five CTest checks passed**.
The current source tree contains no Python scripts; private key catalogs,
generated key files, saves, captures, binaries, and gameplay mods remain
outside publication. Historical results below describe earlier checkpoints.

## Collectibles and derived server quest actions — December 14, 2026

The C# Release build and self-contained publish succeeded. A complete run
with six private ciphertext fixtures and city-save-copy checks passed
**838 assertions**. The six new action mappings are derived from this build's
authored tables and explicitly remain unverified in live gameplay. Tests
cover the exact city parent/subquest IDs, preserving its first cutscene,
world/interaction conditions, costs/rollback, and duplicate effect receipts.
Books, skins, profile cosmetics, furniture, and supported creature ownership
also have native-protocol checks. See [QUEST-ACTIONS.md](QUEST-ACTIONS.md).

The user-requested restart launched the C# economy server and game without
UAC. At 19:40 WIB the native session completed map entry; logs sent prologue
reward updates of 40,000 Coins and 50 BindDiamond. The session later reported
city action 110010600, which the older build did not handle. At 20:05 WIB the
game was restarted with the new derived subquest handler. No game input was
sent by the assistant. The later build's gameplay result awaits user testing.

At 20:13 WIB the client completed map entry on the version-3 backend. Logs
recorded action 110010600 starting child quest 11000; the child subsequently
finished and the parent reached position-trigger step 11001121. No internal
exceptions or transport rejections appeared in the inspected session.
This is backend/client progression evidence; visible story accuracy remains
for the user to assess.

Later native rookie-guide reports lacked handlers. The staged version-4
patch adds durable guide/condition state and exact retry acknowledgements,
including the omitted-zero completion step. It passed the complete 838-check
run and a further 268-check economy/guide/save-copy run using a fresh backup
of the active city save. It has not interrupted or replaced that live session.

## C# economy and city-save compatibility — December 14, 2026

The Release build and self-contained Windows publish completed with zero
warnings/errors. The bundled checks cover 658 assertions; six private
ciphertext fixtures increase that to 676. Adding compatibility checks against
a backup of the user's city save passed 683 assertions. The original backup
remained hash-identical; map and quest steps were preserved in the upgraded
copy. The active game and backend were not restarted for these checks.

Coverage includes native wallets and aliases, holding limits, unique equipment
and motive IDs, pagination/locks, level-up costs, equip/unequip, gem ownership
and cost limits, crafting and rollback, exact system quest reward amounts,
pending/retried receipts, and database reopen. Five independent offline native
client-function combinations validate the C# owned-attribute merger. The 117
historical exchanges now include explicit economy corrections instead of
claiming that the earlier stack-only inventory was correct.

The published C# executable started on separate TCP/UDP port 32014 and HTTP
32080, passed its HTTP readiness check, stopped normally, and reported SQLite
`quick_check=ok`. This smoke test establishes startup, not gameplay. The
official shipping executable still hashes to
`a100d60c3fd46452060778bcb6931c290382a3a83080717ee4e717eebcda0b45`.

The [coverage report](content-coverage-20261214.json) identifies all current
gaps. New economy behavior still requires user testing through the game UI;
the campaign remains incomplete. See [ECONOMY.md](ECONOMY.md).

## DLL using original installation resources — December 14, 2026

The DLL session progressed beyond the empty blue screen and entered the
prologue map. The official launcher started the game, and a separate adapter
loaded into its process. This flow copied no 8.7 GB resource profile.

- The native Release x64 build succeeded with MSVC; all three CTest checks passed.
- The manifest verified 79 local archives. Adapter logs recorded `accepted=79,rejected=0`.
- Initially unavailable mount bindings were retried from a callback on the game thread, without calling unvalidated addresses.
- Shader compilation completed, the login screen appeared, and C# handled account/role/map flows.
- `SC_ENTER_MAP` and `SC_FIN_ENTER_MAP` returned `result=0` for map `205001001001`.
- The male protagonist, NPCs, stairs, and quest markers appeared with UID `1337`. The user confirmed success.
- The backend received UDP location reports. Automated movement input was insufficient to attribute a specific coordinate change.
- SHA-256 hashes of 147 core installation files outside `Saved` remained identical. The older `Saved` baseline already differed because observed patches predated this session; no complete before/after hash comparison of all `Saved` resources is claimed.

Subtitles still contain `TransInfo` fallbacks; savepoint unlock/sync still
return unsupported errors. Map entry does not establish complete quests,
combat, bosses, or city/open-world content. Runtime captures, player saves, and
adapter binaries are not committed. Connection source is in `client_bridge/`
with build and launcher helpers; gameplay mods remain excluded.

## Adapter source publication — December 14, 2026

Source in `client_bridge/` came from local adapter checkpoint `5616232`.
Publication changes installed the manifest/license into the package, updated
CLI status descriptions, and added build/launcher helpers. Hook/mount
algorithms used by the map session above were unchanged.

- The build helper was tested through Windows PowerShell from the public checkout, without using the older local adapter's build output.
- CMake selected Visual Studio 18 2026 and MSVC 19.51.36252.0, Release x64; the build and all three CTests passed.
- Package installation produced the connector, DLL, INI, manifest, notices, and licenses. The manifest contains metadata only; no game resources are packaged.
- `Start-Private-Client.cmd -GameDirectory "<install>" -CheckOnly` verified file identities and the active HTTP backend, exiting with code `0`.
- Hashes of 11 native dependency files matched the vendor inventory. The commit included no binaries, logs, saves, dumps, game archives, or gameplay-mod source.

`-CheckOnly` does not launch a game or load a DLL into it. This public package
build was not tested in a new map session; map evidence remains from the earlier
session above. The previous C# result remains 500 assertions; publishing the
adapter did not change the backend implementation.

## C#

Windows 11 x64, .NET SDK 10.0.302. The Release build completed without warnings
or errors. Publishing `win-x64 --self-contained true` succeeded.

The published executable was also tested on temporary ports and a temporary
database: `SERVER_READY`, followed by `SERVER_STOPPED` with exit code `0`.
The C# `db status` CLI returned `quick_check=ok`; `db backup` created a
migration-save snapshot and verified its integrity. Locked-mode solution
restore remained consistent after Windows publishing.

```powershell
dotnet run --project tests/Qyokala.Server.Tests -c Release
```

Result: **500 assertions passed**, including **117 synthetic request/response
exchanges** from the pre-migration implementation. Comparisons check command
IDs and protobuf content semantically, ignoring runtime timestamps and
equivalent default-field representations. Fixtures use synthetic data/session
keys, not player captures or game resource keys.

Coverage:

- BLAKE2b KDF and AES-GCM bytes match the reference. Invalid tags do not consume sequences; TCP replay is rejected.
- Envelopes, varints, and ports are bounded; truncated input and duplicate envelopes are rejected.
- Startup, characters/teams, attributes, settings, quests/actions, chat, inventory, and features match the reference.
- Exactly 1 MiB of settings is accepted; merges exceeding the limit are rejected with value/version rollback.
- Unowned teams, unknown level attributes, incorrect world-tracking IDs, and undeclared variables are rejected.
- Version-zero saves, inventory, characters, and quests survive database reopening; backups and SQLite integrity are checked.
- Socket clients perform X25519/ClientFinished, account/role/map flows, arrival notifications, TCP heartbeats, and encrypted UDP locations over ephemeral ports.
- UDP replay, nonce reuse, cached duplicate replies, server clocks, and key direction are checked.
- Kestrel HTTP accepts the `/1.0/Release/` prefix, preserves contract field names, and logs method/path/status without query strings. Unimplemented optional routes still return 404.

The pre-migration implementation and its one-time generators have been removed
from the current source tree. The committed fixture remains unchanged and runs
without Python; its historical source and SHA-256 are documented in
[fixture provenance](../tests/Fixtures/README.md). One older bug was fixed when
generating it: the `FriendRelationData` descriptor has no `is_online` field.

After removing the legacy Python backend and one-time migration tools, a new
isolated output directory passed locked-mode restore, a Release build with no
warnings/errors, and all 500 C# assertions. The committed fixture hash remained
unchanged. The retained optional archive-verification helper independently
verified all 79 installed archives with zero resource bytes copied.

## Local client after migration

Staging client 1.0.1.1 was tested against C# with a copy of an older story save.
The original save remained intact. Observations:

- Encrypted TCP handshake and authenticated TCP/UDP heartbeats.
- Account/role/map login until the Airship appeared.
- Male protagonist `1002` was visible; native logs showed `AttrDataNum=63`, `HP=7056000`, and `MAXHP=7056000` in protocol units.
- Quest `10001`, type `1`, remained at step `1000116`, objective “Discuss a plan with your partner”. Migration did not reset it.
- Saved positions were read and UDP locations persisted. This session's movement-input test did not establish a coordinate change; location events do not prove new movement.
- The UI showed green `0ms` ping, and the server clock no longer used the zero-valued template.

Further startup generated **two unsupported responses**, `result=100`, for
`CS_SAVEPOINT_UNLOCK` and `CS_SAVEPOINT_SYNC`; the client logged savepoint
errors. No internal backend exception was found in the inspected session.
These observations do not establish success for every gameplay operation.

That client still used staging configuration and Lua extensions, including
localization, resume, and diagnostics. No mod DLL was loaded in this backend
test. The result **does not establish an unmodified client**. Resource/audio/
shader components and the client SDK continued to report separate errors.

## Gameplay limitations

Pre-migration Python tests previously established movement in DarkFactory,
3,485 items from `/give all`, and attack HUD/input activation through a client
extension using `/battle`. Those results do not establish native C# combat on an
unmodified client. C# inventory/chat handlers are checked through fixtures.

Boss spawning, enemy damage, all cutscenes/subtitles, and the campaign through
the open world **remain unverified**. Encrypted battle data, some temporary
teams, savepoints, and some resources are incomplete. Handlers do not fabricate
success, quest rewards, or monster statistics.

Runtime logs, player saves, dumps, game clients, and mods are excluded from Git.
Subsequent separate-profile testing is documented in
[CLIENT-CLEAN.md](CLIENT-CLEAN.md).
