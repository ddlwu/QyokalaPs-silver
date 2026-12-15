# Native response routing and menu initialization

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

The December 15 update adds real `CS_REQ_ABYSS_INFO` preview data and
nonempty City Events lists before this fallback. Abyss info now succeeds
with authored, unplayed layers; combat entry and settlement still use
explicit unavailable replies. See [City Events and Agenda](CITY-EVENTS.md).
The historical routing failure and its original correction are retained
below as evidence of the request/response contract.

## Failure and correction

The client requested `CS_REQ_ABYSS_INFO` (22100), but the old fallback tried
`SC_REQ_ABYSS_INFO`. The native response is `SC_RES_ABYSS_INFO` (22101).
No response was sent, leaving the Abyss initialization and activity-page
preparation waiting while the city remained blurred behind the menu.

The matching client `s_CSM_AS_AbyssMain.OnAbyssInfoRsp` clears its pending
query and waiting-list handle on both success and failure. The activity UI's
`_OnActivityQueryFinished` calls `CancelActivityPreparation("QueryFailed")`
on failure. An explicit unavailable response therefore reaches the client's
existing cancellation path. Sending an invented successful activity snapshot
would misrepresent the server's actual support.

`rust/server/src/game/content.rs` resolves native status replies from the
build-verified command catalog and protobuf descriptors. It preserves exact
CS/SC pairs and handles unambiguous REQ/REQUEST and RES/RSP/RESP/RESPONSE/ACK
prefixes or suffixes. Abyss info has an explicit contract verified against
the native schema and client handlers. Ambiguous pairs and replies without
a scalar numeric `result` or `ret` are not assigned an invented failure packet.

The fallback runs after existing gameplay handlers. It returns the build's
`ENM_TEXT_CMD_FORBIDDEN_BY_SERVER` value, preserves compatible scalar ID
fields used for request correlation, and logs `APPLICATION_UNSUPPORTED` with
the request, response, and contract evidence. It does not award items, enter
an activity, change quest progress, or declare a feature implemented.

The quest dispatcher also checks command ownership before reading scalar
task IDs, so another feature's repeated or structured fields cannot be cast
as quest IDs accidentally. Existing initialization contracts are retained.

## Audit scope

The matching catalog contains 429 client commands; 418 have message schemas.
There are 400 resolvable status-response contracts and 18 special/no-status
contracts requiring explicit handling or classification. The latter include
already implemented special-name replies and notification commands.
These counts describe routing, not completed gameplay features.

The generated [response-contract audit](response-contract-audit-20261214.json)
lists every resolved pair, its evidence, and the remaining special contracts.
That response-contract JSON is a historical snapshot. Current Rust tests and the separate content-level audit run with:

```powershell
cargo test --workspace --locked
.\target\release\qyokala-server.exe --data server --audit-content
```

The Rust content audit prints to standard output; it does not regenerate the historical response-contract file. The historical generator read verified protocol
data and does not open the player database or start the game.

The Release regression run passed **1,585 assertions** with a captured
city-save backup. Checks include:

- Native encoding/decoding of all 400 unavailable status responses, with no
  fabricated activity or reward state.
- All 106 valid parameterless client requests through fresh, entered-world
  application sessions, using rolled-back transactions in a disposable save.
  Each produced native replies without an exception or a silent wait.
- Abyss info/entry/progress/rewards and other menu chains, including housing,
  battle pass, vehicle changes, newspaper publication, and Wanted queries.
  Known initialization replies stay compatible; unavailable operations fail
  explicitly. A normal party query still works after each activity query.
- The exact Abyss-info request over real encrypted TCP after authenticated
  resumption, followed by another successful gameplay query and UDP sync.
- Preserved quest state, balances, and save integrity during failed activity
  probes; the source city-save backup remains unchanged.

These checks do not verify every menu visually, populate missing activity
schedules, or implement Abyss combat, housing, or other gated gameplay.
The user performs the in-game menu and movement checks after restart.

## Advertised web routes

The advertised `/announcement` URL, including the native version prefix,
now serves an HTTP 200 UTF-8 HTML page with explicit local-server notices and
`Cache-Control: no-store`. It previously returned 404. The page does not
claim to contain official announcements or time-limited activity schedules.
Unknown routes remain explicit 404 responses, and no update manifest or
resource data is invented.
