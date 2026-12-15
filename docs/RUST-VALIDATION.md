# Rust validation checkpoint — 2026-12-15

## Rust-only repository checkpoint

The current tree removes the C# server, client tools, test projects, solution,
SDK pin and NuGet lock files. The historical implementation remains in Git at
`f20ab4f`. Fixed JSON reference fixtures are unchanged.

The Cargo workspace now contains `qyokala-server` and
`qyokala-client-tools`. `Start-Private-Server.cmd --help` and
`Prepare-ClientContent.cmd --help` both executed Rust binaries successfully.
The primary server wrapper enables TCP/UDP 31214 with Hyper HTTP 31280.
Source adapter INI and default settings also use HTTP 31280.

Checks passed after removing C#:

- `cargo fmt --all --check` and Clippy for all workspace targets with warnings denied.
- **37 Rust tests:** the 34 server checks documented below and three synthetic
  preparation scenarios. The preparation tests also passed after the final
  template-path validation adjustment.
- Native Release build and **all five CTest checks**, including default endpoint
  routing, reflection dispatch, private user data and key-format validation.
- Release build of `qyokala-client-tools`; SHA-256:
  `686f2ea994e4f53dbd17acbf6b10aa542dc9a184a3a2d01eb337cb00350e9a41`.
- No tracked `.cs`, `.csproj`, `.slnx`, NuGet lock file or `global.json` remains.
  Markdown links resolve, and active launch scripts do not invoke `dotnet`.

Synthetic preparation checks cover read-only source identity, numeric mount
order, exact native GUID/Base64/FILETIME fields, zero resource copies,
check-only output behavior, rejected paths and failure-before-publication.
No live installed resource preparation is claimed by those tests.

The server gameplay source is unchanged by this repository cleanup. Its prior
Release artifact/checkpoint is retained below. Existing game/server processes,
private saves and prepared packages were not replaced. The earlier handoff
displayed the native Rust login screen; full gameplay remains unverified.

## Earlier backend migration checkpoint

Environment: Windows x64, Rust/Cargo 1.95.0, MSVC toolchain.
HTTP uses Hyper directly with Tokio. The runtime dependency graph contains
neither Axum nor Tower; Cargo.lock pins the resolved dependencies.

The following commands passed against the migrated source:

```powershell
cargo fmt --all --check
cargo clippy --workspace --all-targets --locked -- -D warnings
cargo test --workspace --locked
cargo build --release --locked -p qyokala-server
.\target\release\qyokala-server.exe --help
.\target\release\qyokala-server.exe --data server --audit-content
```

**34 tests passed**, with zero failed or ignored:
12 library tests; 1 attribute fixture; 1 battle codec fixture; 6 gameplay
integration tests; 2 HTTP tests; 7 migration/account/codec tests;
1 native-controller Lua test; and 4 transport tests.

The Release build completed successfully and its CLI help/content audit ran.
Artifact: `target/release/qyokala-server.exe`.
SHA-256: `8d5eea4793615d1e5694f3fa3e92438c6e9e6346fa58f4f7c340fcd9225e1042`.
This identifies the local checked binary, not a published prebuilt release.

## Independent references and protocol checks

| Evidence | What was checked |
| --- | --- |
| Channel crypto fixture | All four committed X25519/BLAKE2b channel keys and AES-GCM bytes, nonce/replay rejection and tamper detection |
| Native battle fixture | Six independently recorded encryption contexts, native RC4 capture and decoded row/protobuf bytes |
| Other battle modes | AES/XXTEA encode/decode roundtrips; these do not claim independent native ciphertext captures for those modes |
| Attribute fixture | Exact signed combined character, equipment and base-Motive values against unchanged native reference output |
| Motive progression fixture | Authored material EXP/coin plans and level results against unchanged reference plans; locked-feed rollback and non-destructive rejection |
| Historical envelopes | All 117 committed synthetic exchanges decode/re-encode semantically; this is codec coverage, not replayed gameplay |
| Malformed input | Truncated/overflow wire fields, duplicate envelope headers, schema mismatches, bounds and identity validation |

## Executed behavior checks

- Distinct usernames have separate numeric identities and databases. Password
  ownership, concurrent first-registration conflict, immutable tutorial choice,
  reopening and empty starter economics are checked.
- Real ephemeral Hyper sockets serve health and reject oversized request bodies
  and wrong Host headers. In-process HTTP checks cover login cookies,
  ownership, origin checks, profile API and account-isolated history.
  A caller-supplied role query cannot select another account's draws.
- Real encrypted TCP/UDP sockets cover handshake, account/role/map protocol,
  native replies, clock/UDP acknowledgment, reconnect/takeover, stale generation
  rejection, replay ordering, capacity/expiration and shutdown cleanup.
- Economic tests check per-account grants, atomic rollback after a later invalid
  reward, exact paid-gacha costs, unpaid-draw rejection, persisted counters/
  history and deterministic pity selection.
- Progression tests check Motive Amplify plans, protected feed instances,
  durable menu objective/reward state, sign-in retry and world-clock persistence.
- Bot tests check idempotent /give all, maximum character/talent/constellation
  states, max player/world levels, /unlock all and native menu response encoding.
  Unlocking preserves quests, and repeated operations do not duplicate assets.
  Observed Phase Plan/achievement state changes produce notifications.
- Quest tests check persisted letter delivery/read/matching reply predicates,
  rejection of forged progress/foreign options, transactional case/clue changes,
  retained hidden-case ownership and one-time quest gift-quota preparation.
- Combat tests check native encounter retries/identity, encrypted boss-attribute
  rows, valid/invalid leave and logout cleanup. They do not simulate damage
  or establish an in-game boss spawn.
- Temporary-team tests check build-verified profiles, protagonist gender,
  partner identity, source queries/member switching, restoration and preservation
  of owned characters.
- Travel tests check authored story arrival committed only at FIN_ENTER_MAP,
  temporary-team retirement, immutable early-parallel return positions, stale
  position rejection and scoped unfinished-quest resume. Old-world position
  packets during map loading are ignored without persisting them.
- Interrupted encounter recovery replays only the authored checkpoint interval
  and preserves earlier progress. Patrol coordinate encoding uses exact decimal
  hundredths and rejects invalid fractional/overflow values.
- The native login extension runs under Lua 5.4 with a controller double:
  caption/toggle, original Start forwarding, credentials, build gating and
  duplicate installation. This does not prove native rendering or loading.

All behavior tests use disposable state and ephemeral ports. They do not launch
.NET, control or inspect a game process, install a DLL, request UAC or change
official game files. No existing game/server process was restarted.

## Content audit and blockers

The checked Release binary generated
[`RUST-CONTENT-AUDIT.json`](RUST-CONTENT-AUDIT.json). It found 950 task
definitions, 6,601 steps, 9,700 actions, 3,485 item definitions, seven configured
gacha pools, 24 configured quest operations and 76 admitted logical map IDs.
Logical aliases can share a physical level. These are catalog counts, not
playability or completion percentages.

Ten server-action types remain unresolved, covering 332 authored actions:

| Type | Action count | Missing evidence |
| --- | ---: | --- |
| 9 | 1 | Legacy evidence identity and native operation |
| 10 | 1 | Legacy evidence workflow and native operation |
| 23 | 219 | World-context transition, return position and optional mode semantics |
| 27 | 13 | Item-use/read/decryption completion predicate |
| 28 | 6 | Dungeon unlock/count/completion semantics |
| 33 | 1 | Official behavior for action 4100600100 |
| 43 | 1 | Official behavior for action 4100800200 |
| 51 | 3 | Guide state transition and required condition |
| 52 | 1 | Shop interaction predicate for action 1100304000 |
| 54 | 86 | Quest operation and boolean polarity |

Configured operations can still remain pending when their referenced legacy
content or parameter mode is unavailable. Their metadata retains
`runtime_verified: false`. No automatic completion or fabricated official
behavior is substituted.

The full official campaign, damage/settlement, every item effect, all menu
mechanics, native UI deployment, subtitles and in-game results are **unverified**.
The existing backend's explicit unavailable/template-only paths remain bounded
as described in [parity](RUST-PARITY.md). Equivalent-workload latency/memory
measurements have not been made; no performance gain is claimed.

The next evidence needed for unresolved actions is a matching official
request/state transition or a recovered subsystem contract identifying the
operation and its parameters. After native integration is ready, validate
Play/Skip, account isolation, reconnect, paid gacha/claims, Amplify/equipping,
quest actions and parallel-world return in the actual client before enabling
the normal gameplay launcher or changing gameplay_ready.
