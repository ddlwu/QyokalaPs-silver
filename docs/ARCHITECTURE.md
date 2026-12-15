# Rust architecture

Two Cargo packages share one workspace: `qyokala-server` and
`qyokala-client-tools`. The server handles HTTP, native transport, gameplay
and SQLite in Rust. The preparation tool is a separate executable and is
never launched by the gameplay server.

```mermaid
flowchart LR
    Client[Client + native adapter] -->|HTTP| HTTP[Hyper HTTP/1.1]
    HTTP --> Accounts[Account registry]
    Client -->|Encrypted TCP / UDP| Gate[Transport and session generations]
    Gate --> Codec[Build-verified protobuf codec]
    Codec --> Game[Serialized game application]
    Game --> Domains[Economy / quest / combat / menus]
    Domains --> Profile[Account-owned SQLite profile]
    Accounts --> Profile
```

| Source | Responsibility |
| --- | --- |
| `rust/server/src/main.rs` | CLI, listener startup and bounded shutdown |
| `http.rs` | Direct Hyper routing, bootstrap, bounded bodies, account/profile/history API |
| `accounts.rs`, `profiles.rs` | Argon2 ownership, tickets, numeric paths and transactional starting policy |
| `crypto.rs`, `transport.rs` | X25519/BLAKE2b/AES-GCM, TCP sequencing, UDP replay window, resume and cleanup |
| `protocol.rs` | Hash-verified dynamic descriptors, bounded protobuf and envelopes |
| `game/mod.rs` | Application dispatch, database savepoint and in-memory rollback |
| `game/content.rs` | Build/hash validation, shared content and indexed lookups |
| `game/economy*.rs`, `gacha.rs`, `motives.rs` | Atomic assets/costs, receipts, local gacha and progression |
| `game/quest_actions.rs`, `quests.rs`, `travel.rs` | Lifecycle, action pump, map admission and return continuity |
| Other `game/` modules | Cases, letters, combat, affinity, teams, activities and menu state |
| `rust/client-tools/` | Read-only installation validation and preparation of local manifests/key files |
| `client_bridge/` | Separately built C++20 adapter and synthetic native tests |
| `server/` | Protocol descriptors, content manifests, policies and SQL schema |
| `tests/Fixtures/` | Fixed independent protocol/numeric references |

HTTP uses Hyper directly through `http1::Builder`, `service_fn`,
`TokioIo` and Tokio. Axum and Tower are absent from runtime dependencies.
Password and database work runs on bounded blocking workers. One session's
application processing is serialized; resume replaces its transport generation,
so stale connections cannot mutate its profile.

Native states are connected, account, role, map-ready and entered. Map admission
validates identity and destination. Intent is persisted separately from the
committed map; FIN_ENTER_MAP commits arrival. Late position packets during
loading do not overwrite the destination. Unreal positions are centimeters,
Z up; rotation is pitch/yaw/roll in degrees.

Each request owns a SQLite savepoint. Asset operations use nested savepoints.
Encoding failures roll back writes; failed requests also restore battle,
temporary-team, travel and menu state. Durable receipts prevent repeated
costs/grants. Per-account databases prevent another username from reading or
mutating a profile by guessing role/instance IDs.

Content is loaded once, checked against matching-build manifests and shared
through `Arc`. Table/item and Motive growth lookups have indexes.
Explicit limits cover frame size, response batches, graphs, counts, connection
capacity and session retention. These are local policy, not official limits.

The [parity list](RUST-PARITY.md) distinguishes implemented behavior, template
reads and unrecovered operations. The [validation checkpoint](RUST-VALIDATION.md)
separates reference checks, socket tests and actual client observations.
