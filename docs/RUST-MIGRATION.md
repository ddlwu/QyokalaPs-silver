# Rust backend: setup and maintenance

The gameplay implementation is in `rust/server/src/game/`. Hyper HTTP/1.1,
encrypted native TCP/UDP, account ownership, SQLite and gameplay execute in
the Rust process. There is no C# subprocess, assembly loader or C# proxy.
Hyper is used directly through `http1::Builder`, `service_fn` and Tokio I/O;
Axum and Tower are not runtime dependencies.

This is an experimental migration of the existing backend's recovered behavior.
It does not claim all official mechanics, complete campaign progression or
in-game compatibility. See [parity](RUST-PARITY.md) and [validation](RUST-VALIDATION.md).

## Build and run

Use Windows x64, Rust 1.95.0 and MSVC C++ build tools. SQLite is compiled from
the bundled dependency. `Cargo.lock` pins resolved versions.

```powershell
cargo fmt --all --check
cargo clippy --workspace --all-targets --locked -- -D warnings
cargo test --workspace --locked
cargo build --release --locked -p qyokala-server
.\Start-Rust-Server.cmd --experimental-gate-port 31214
```

The launcher uses `target/release/qyokala-server.exe` when present; otherwise
it builds with Cargo. Rebuild after source changes to avoid using a stale binary.

HTTP listens on loopback port 31280. The explicit gateway argument binds both
TCP and UDP on 31214. Advertised ports come from successful bindings. Omitting
the argument starts only the HTTP account/review surface and returns HTTP 503
from `/server_info`. Health continues to report `gameplay_ready: false`.
`Start-Private-Server.cmd` now starts the Rust gateway; source adapter settings use HTTP 31280. Existing private package INIs are not overwritten.

```powershell
.\Start-Rust-Server.cmd --http-port 31281 --experimental-gate-port 31215 --state server/state/rust-test --data server
```

Do not share a live profile database between old and new backends. Alternate
state paths and ports allow isolated testing without interrupting an existing
game session. Existing single-profile C# saves are not silently imported or
assigned to the next username; an explicit, backed-up import tool is still needed.

## Accounts, tutorial policy and storage

Open `http://127.0.0.1:31280/login` for the browser review UI. It offers one
Click Start action and Play/Skip tutorial choices. This browser UI does not
launch the game.

Usernames are trimmed and case insensitive, with 1–32 ASCII letters, digits,
dots, underscores or hyphens. Passwords are 1–128 UTF-8 bytes and stored as
salted Argon2id hashes. The registry is `server/state/rust/accounts.sqlite3`;
each account has `profiles/<numeric-account-id>.sqlite3`. Usernames are never
used as paths. The role ID is `10000 + account ID`.

The selected starting mode is immutable after account creation:

- Play starts at the authored prologue.
- Skip starts in city map 100001001001 with checkpoint quests
  10001/11000/11001 completed, quest 11002 active, 343 rookie guides completed
  and 110 graphic guides read. Checkpoint rewards are recorded as skipped,
  never granted later by the reward pump.
- Both policies begin with the male protagonist and no granted currency,
  equipment or Motives. This is local policy, not an official skip API.

`server/profile-defaults.json` defines the matching-build policy.
Account registration precedes transactional profile initialization so a failed
first attempt can be retried by its owner. WAL, foreign keys and a busy timeout
are enabled. Stop the backend before copying the registry and profile directory;
account ownership requires both. Keep local state out of Git.

The native controller source is
[`QyokalaLogin.lua`](../client_bridge/login/QyokalaLogin.lua). It reuses
existing controls for Click Start and the tutorial selector and passes the
explicit `QY1|play|username` / `QY1|skip|username` extension to Rust.
It is tested in Lua with a controller double. A private-session script loader
and in-game rendering remain unverified; placing a loose Lua file beside the
adapter does not install it. No official game file is edited by this migration.

HTTP uses a random ten-minute HttpOnly, SameSite=Strict session cookie.
Tickets are hashed in storage. Profile/history ownership is derived from that
ticket, not a caller-supplied role ID. The history endpoints are
`/records`, `/records.json` and `/api/gacha/history`, limited to the last
100 draws of that account. The native WebView cookie handoff is not yet verified;
sign in at `/login` for browser history access.

## Gameplay configuration

`server/content/` and protocol descriptors are checked against committed
manifests and the reference executable SHA-256:
`a100d60c3fd46452060778bcb6931c290382a3a83080717ee4e717eebcda0b45`
(build 1.0.1.1). Other builds are unsupported. Do not relabel edited content
as verified metadata.

Operator policy is separate from recovered content:

- `server/gacha-private-defaults.json`: banner membership, local weights,
  costs, hard pity, featured guarantee, schedule, daily/total limits,
  duplicate rewards, rebates and self-selection.
- `server/content/events_policy.json`: local activity reset/time policy.
- Gacha rules are explicitly private-server probabilities. They are not
  presented as official probabilities. Invalid identities, weights, costs,
  bounds or build hashes reject startup.

Content is loaded once and shared through `Arc`; item/table identities and
Motive growth profiles have lookup indexes. Per-session processing is serialized.
Database and password work runs on bounded blocking workers. Transactions cover
inventory, wallet, claims, costs and their notification encoding. A later
failure rolls back earlier writes; failed battle/travel requests also restore
their in-memory state. Reward and effect receipts prevent repeat grants.

Gacha overflow for eligible raw materials uses a durable per-account reserve.
A successful draw records the exact cost, counters, history and reward together.
The reserve is retried after ordinary commands, with bounded batches.

## Local command bot

Use in-game chat with Qyokala Bot on the experimental backend. Commands affect
only the authenticated profile; these are local administration tools.

```text
/give <item_id> <quantity>
/give all [characters|weapons|currency [target]|costumes]
/wallet
/inventory
/stamina max
/level max
/reputation max
/character max
/talent max
/constellation max
/unlock all
/quest list
/quest start <id> [type]
/quest next <id> [type]
/gacha rules
/gacha overflow
/gacha claim
/worldskill points <tree> <balance>
/battle [stop]
```

Bulk grants skip unsupported effects and respect holding limits. Repeating
max/unlock operations preserves existing progress and avoids duplicate grants.
Character/talent maxima use available authored profiles and current caps.
`/unlock all` opens authored feature/condition gates, verified maps,
teleports, savepoints, regions and cases/clues/evidence; it does not complete
quests, deductions or rewards. `/quest next` is an explicit debug skip.
Battle-practice text is the historical local adapter signal; it does not prove
a client feature is active.

## Auditing and diagnostics

A read-only content report needs no server or account database:

```powershell
.\target\release\qyokala-server.exe --data server --audit-content
.\target\release\qyokala-server.exe --data server --inspect-message msg.LetterData
```

The report lists configured quest operations, unresolved types and authored
action counts. It is a content/source audit, not a gameplay completion percentage.

Logs are structured JSON on standard output. For a disposable development run:

```powershell
$env:RUST_LOG = 'info,qyokala_server=debug'
.\target\release\qyokala-server.exe --experimental-gate-port 31214 --state server/state/rust-test 2>&1 | Tee-Object rust-session.log
```

Inspect `GAME_ACCOUNT_BOUND`, `GAME_COMMAND_HANDLED`,
`GAME_COMMAND_ROLLED_BACK`, `QUEST_SERVER_ACTION_COMPLETED`,
`QUEST_SERVER_ACTION_PENDING`, `TEMP_TEAM_UNAVAILABLE` and
`RUST_HANDLER_PENDING` alongside transport errors. The database also retains
quest-pending reasons, effect/reward receipts and an asset audit.
Passwords and login tickets are not logged. Redact account identifiers before
sharing logs publicly.

HTTP limits are 64 connections, 64 headers, 16 KiB parser buffer,
ten-second header/body deadlines and a 4 KiB login body. Game capacity,
session retention, nonce/replay windows and reply bounds are explicit local
limits. Shutdown drains workers within bounded deadlines.
No equivalent-workload performance improvement is claimed yet.
