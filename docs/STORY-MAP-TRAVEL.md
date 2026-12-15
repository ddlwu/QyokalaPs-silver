# Story map transitions

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

The installed official build is pinned by executable SHA-256
`a100d60c3fd46452060778bcb6931c290382a3a83080717ee4e717eebcda0b45`.
The bundled map, main-quest, step, action, variable, character and character
constant tables were compared with the recovered installed-client tables on
December 14, 2026. All compared rows matched, including 472 main quests,
4,399 steps and 6,584 actions. Matching content does not establish that every
server-side feature has been implemented.

## Prologue completion

Quest 10001 ends at step 1000195. Its required action 100019504 requests map
211001001001, with `server_target_type=46`. This is the authored story version
of the city. It loads SP_OW_Main with its own default transform and NPC
distribution. Quest 11001 then starts with scenario 20025. Its final transfer
later selects the exploration version, map 100001001001. The two map IDs must
remain distinct even though they share a world asset.

Previously, the backend accepted only its current map and returned error 207
for the final prologue transfer. It also settled only map-arrival target type
4, leaving target type 46 incomplete. The client had completed the grave scene
but could not proceed to the city.

`MapTravel.cs` now accepts a different supported map only when an active quest
requires that exact destination from the current world. Unknown teleport or
savepoint selections and travel during an active battle remain rejected.
Both the entry reply and ready notification use the requested destination.
The installed map table supplies the first-entry spawn; Airship coordinates
are not copied into the city.

Cross-map travel sends its entry acknowledgement before the independent ready
notification. The local gate defers that notification by 50 milliseconds so
the client can finish registering callbacks after sending its request. This
is a loopback scheduling policy, not a recovered official timing constant.
Normalization retains explicit zero savepoint and teleport selectors on the
wire instead of silently omitting them.

The saved map and quest commit only after a matching `CS_FIN_ENTER_MAP`.
Earlier client action reports receive the current progress without error or
an invented arrival. Confirmed arrival settles target type 46, completes the
prologue and emits the authored successor quest. A repeated finish request
does not repeat quest advancement. If loading is interrupted, the saved old
map and outstanding quest action remain unchanged. An accepted destination is
stored separately in `pending_map_travel_<role>` as a bounded source/target
pair. On reconnect, the server validates it against the still-active authored
quest and resumes initial loading at that destination. Confirmed arrival then
commits the new map and removes the intent. A corrupt, obsolete or unrelated
intent is rejected. This is a local recovery policy, not a recovered official
database format.

The finish-entry response already includes the completed old quest and the
successor's initial step. Quest initialization must not see an obsolete
prologue snapshot and start its old scene while loading the new world.

An obsolete debug login-map override is cleared only after arrival. The old
map's temporary team is retired after restoring the owned team. The saved
boss-victory action and earlier quest progress are retained.

## Validation and remaining scope

Release compilation completed with zero warnings and errors. The full suite
passed 610 bundled assertions, or 628 with six private official-ciphertext
fixtures. New checks cover authorization, pending and duplicate entry, deferred
arrival, saved-map commit, source-position isolation, temporary-team cleanup,
prologue completion, successor initialization, interrupted accepted-travel
recovery, rejection of invalid intents, reconnect, and the separate city
exploration transition. These checks use isolated databases and no game input.

The user completed the boss in the running private session; the backend
recorded `ENM_BATTLE_RESULT_TYPE_SUCCESS`. At 18:47:02 WIB on December 14,
2026, private PID 10180 sent `CS_FIN_ENTER_MAP` for 211001001001 after resuming
the accepted destination. The saved map committed to that city, prologue
10001 finished, successor 11001 started at step 1100140, and the pending intent
was removed. Native read-only observation found SP_OW_Main, both map-ID systems
at 211001001001, and introduction scenario 20025 active. SQLite quick_check
returned `ok`, and the boss-victory action remained complete.

This verifies the recovery through initial loading and activation of the
authored city introduction. The earlier in-session switch remained stuck;
reply ordering alone did not resolve that path. The user retains gameplay
control, so visible subtitle coverage and completing the city story still need
their test. Savepoint persistence, quest rewards, later worlds and complete
campaign fidelity remain unfinished. The city session still returned result
100 for savepoint unlock/sync and the expose monster-list query.
