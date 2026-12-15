# QyokalaPs-silver

A local Silver Palace backend written in **Rust**, with **Hyper HTTP/1.1**,
Tokio, encrypted TCP/UDP and per-username SQLite profiles. The **C++20 x64
connection adapter** remains in `client_bridge/`. Server, client-preparation
tools and tests use Cargo; the current source tree contains no C# projects or
Python backend.

This is an **experimental private server**. Unrecovered quest operations and
unavailable systems remain gated. Backend tests and a visible login screen
do not establish a complete campaign, combat settlement or every menu mechanic.
See [feature scope](docs/RUST-PARITY.md) and [validation](docs/RUST-VALIDATION.md).

Reference client: **1.0.1.1**, executable SHA-256
`a100d60c3fd46452060778bcb6931c290382a3a83080717ee4e717eebcda0b45`.
Other builds are unverified.

## Build and run

Use Windows x64, Rust **1.95.0**, and MSVC C++ build tools. Native adapter
builds also require CMake. Exact Rust dependencies are pinned in `Cargo.lock`.

```powershell
git clone https://github.com/qyokala-dev/QyokalaPs-silver.git
cd QyokalaPs-silver
cargo test --workspace --locked
cargo build --workspace --release --locked
.\Start-Private-Server.cmd
```

Keep the terminal open; **Ctrl+C** shuts down the backend. The launcher starts
the Rust executable, or builds it with Cargo if absent. Rebuild after source
changes so an existing executable does not become stale.

| Service | Default |
| --- | --- |
| Hyper HTTP bootstrap | `http://127.0.0.1:31280/query_client_url` |
| Native TCP and UDP gateway | `127.0.0.1:31214` |
| Browser account/review UI | `http://127.0.0.1:31280/login` |
| Account registry | `server/state/rust/accounts.sqlite3` |
| Individual profile | `server/state/rust/profiles/<account-id>.sqlite3` |

`Start-Private-Server.cmd` explicitly enables the experimental gateway.
`Start-Rust-Server.cmd` without arguments serves only HTTP account/review
routes and advertises no game gateway. Health retains `gameplay_ready: false`.

For separate test ports and data:

```powershell
.\Start-Private-Server.cmd --http-port 31281 --experimental-gate-port 31215 --state server/state/rust-test
```

No .NET runtime or Python installation is needed. A prebuilt deployment needs
the Rust executable and matching `server/` data directory; paths are relative
to the working directory. SQLite is bundled. See [running](docs/RUNNING.md).

## Accounts and tutorial choices

Each username owns a separate profile. Names are trimmed, case insensitive
and limited to 1–32 ASCII letters, digits, dots, underscores or hyphens.
Passwords are salted Argon2id hashes. The starting mode is fixed at creation;
logging in never resets an existing save.

The browser UI has one Click Start action and Play/Skip choices.
The authored [native controller extension](client_bridge/login/README.md)
has not been deployed in-game. The current native screen still uses
**Online Login**; its local username extension supports:

```text
QY1|play|myname
QY1|skip|myname
```

Plain usernames default to Play. Skip starts in the city with checkpoint quests
and gameplay guides skipped, without granting checkpoint rewards or /give-all
items. Both modes begin with the male protagonist. Existing single-profile
saves are not automatically imported. See [database integration](docs/DATABASE.md).

## Client adapter and resource preparation

The adapter redirects connection configuration for its process lifetime and
mounts already installed archives. The engine uses resources at their original
paths; preparation copies **zero game-resource bytes**. It does not edit official
game payloads. Normal engine caches and logs still use the selected user-data
directory.

Build the adapter and prepare a local package:

```powershell
.\Build-ClientBridge.cmd
.\Prepare-ClientContent.cmd installed --install "<game installation>" --check-only
# For the complete installed archive set, supply your own verified private catalog:
.\Prepare-ClientContent.cmd resources --install "<game installation>" --keyring "<private catalog.json>"
.\Start-Private-Client.cmd -GameDirectory "<game installation>"
```

The source adapter INI defaults to HTTP port 31280. Existing prepared packages
are not overwritten automatically; check their `Qyokala.ClientBridge.ini`.
A private user-directory launch is available through the adapter's
`--game-userdir` mode. See [adapter instructions](client_bridge/README.md)
and [client preparation tools](rust/client-tools/README.md).

Game files, assets, private resource keys, saves and gameplay mods are excluded.
NoClip, ESP and ImGui mods belong to the separate mod project.

## Features and limits

Rust implements transactional economy/inventory, local configurable Revelation,
character/Motive growth and equipment, talent/constellation state, battle
registration and encrypted attributes, temporary story teams, quest lifecycle,
24 configured quest operations, travel/parallel return, cases/letters,
affinity, activities, shops and menu handlers.

Ten quest-action types still lack verified semantics. Some menus retain only
read initialization; unknown item effects, authoritative battle rewards and
other unresolved systems remain gated. The [content audit](docs/RUST-CONTENT-AUDIT.json)
lists actual definitions and blockers; its counts are not gameplay percentages.

```powershell
.\target\release\qyokala-server.exe --data server --audit-content
$env:RUST_LOG = 'info,qyokala_server=debug'
.\Start-Private-Server.cmd
```

Gacha probabilities, costs, guarantees and limits are explicitly local rules
in `server/gacha-private-defaults.json`. They are not official probabilities.
The local bot supports `/give all`, `/unlock all`, progression commands,
quest diagnostics and gacha reserve commands; see [maintenance](docs/RUST-MIGRATION.md).

## Development

```powershell
cargo fmt --all --check
cargo clippy --workspace --all-targets --locked -- -D warnings
cargo test --workspace --locked
```

Fixed protocol, battle and numerical fixtures remain under `tests/Fixtures/`.
They contain synthetic/reference data, not player credentials. Rust tests use
disposable profiles and ephemeral ports. See [architecture](docs/ARCHITECTURE.md).

The previous implementation is available in Git history at
[`f20ab4f`](https://github.com/qyokala-dev/QyokalaPs-silver/tree/f20ab4f).
Current instructions and launchers use Rust. Historical measurements in
[the old validation log](docs/VALIDATION.md) must not be treated as current
Rust gameplay verification.

Original project code uses the [Qyokala Community License 1.0](LICENSE).
See [third-party notices](THIRD_PARTY_NOTICES.md) for dependency and client-derived
material exclusions.
