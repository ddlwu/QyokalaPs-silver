# Running the Rust backend

Use Windows x64, Rust 1.95.0 and MSVC C++ build tools. No .NET or Python runtime
is required. The matching client is build 1.0.1.1; other builds are unverified.

## Build and start

```powershell
cargo test --workspace --locked
cargo build --workspace --release --locked
.\Start-Private-Server.cmd
```

This starts native Rust HTTP at `127.0.0.1:31280` and TCP/UDP at
`127.0.0.1:31214`. It does not select a published legacy executable.
Rebuild after source changes; the launcher prefers an existing Release binary.

To serve only account/review HTTP routes:

```powershell
.\Start-Rust-Server.cmd
```

HTTP-only mode advertises no gateway. The native gateway remains explicitly
experimental and health reports `gameplay_ready: false`.

## Options and data

```powershell
.\target\release\qyokala-server.exe --data server --state server/state/rust-test --http-port 31281 --experimental-gate-port 31215
```

| Option | Behavior |
| --- | --- |
| `--data DIR` | Matching content/schema/protocol data, default `server` |
| `--state DIR` | Account registry and numeric profile files, default `server/state/rust` |
| `--http-port PORT` | Loopback Hyper port, default 31280 |
| `--experimental-gate-port PORT` | Explicit native TCP/UDP port; omitted in HTTP-only mode |
| `--audit-content` | Read-only content/support report; no account database is opened |
| `--inspect-message msg.Type` | Inspect a recovered message descriptor |
| `--help` | Show CLI options |

Run from the repository root or pass explicit data/state paths. Bind failure
does not stop another process. Do not share a live database with a different
backend. **Ctrl+C** requests bounded shutdown.

For a source build on a deployment PC, use Cargo. For a prebuilt deployment,
keep the executable and matching `server/` directory together with the
required Windows MSVC runtime. SQLite is bundled. The source distribution does
not include game files, keys or prebuilt binaries.

## Client connection

Build the adapter with `Build-ClientBridge.cmd`, prepare its manifest with
the Rust `Prepare-ClientContent.cmd`, then use `Start-Private-Client.cmd`.
The source INI defaults to HTTP 31280. Previously prepared packages retain
their own INI; update that private configuration when selecting another port.

For a writable private user directory without elevation, see
[NO-UAC-CLIENT.md](NO-UAC-CLIENT.md). For startup/resource details, see
[CLIENT-CLEAN.md](CLIENT-CLEAN.md) and [the adapter](../client_bridge/README.md).

The native screen currently uses **Online Login**. Plain usernames select
Play; an account created with `QY1|skip|username` selects the local city/guide
skip policy. Existing account modes and saves are preserved.

## Logs and interpretation

```powershell
$env:RUST_LOG = 'info,qyokala_server=debug'
.\Start-Private-Server.cmd
```

Structured JSON logs go to standard output. `RUST_HTTP_READY` and
`GATE_READY` establish listeners; `GAME_ACCOUNT_BOUND` establishes account
binding. `GAME_COMMAND_HANDLED` records a command/reply count.
`GAME_COMMAND_ROLLED_BACK`, `QUEST_SERVER_ACTION_PENDING` and
`RUST_HANDLER_PENDING` identify failures or missing behavior.
Success at one stage does not prove rendering, input or campaign progression.

Private saves, logs and preparation outputs are ignored by Git.
See [DATABASE.md](DATABASE.md) for ownership and backups, and
[RUST-VALIDATION.md](RUST-VALIDATION.md) for actual checks.
