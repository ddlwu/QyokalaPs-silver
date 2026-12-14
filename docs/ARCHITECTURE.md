# C# architecture

One .NET 10 process runs Kestrel for HTTP bootstrap and `TcpListener`/`UdpClient` for SilverNet. The runtime uses no Python subprocess, adapter to another backend, or game-mod library.

```mermaid
flowchart LR
    Client[Client 1.0.1.1] -->|HTTP| HTTP[Kestrel bootstrap]
    Client -->|Encrypted TCP / UDP| Gate[Gate + GateSession]
    Gate --> Schema[Protobuf catalog]
    Gate --> App[GameApplication]
    App --> Features[Quest / startup / social / position / team]
    Features --> Store[ProfileStore]
    App --> Store
    Store --> DB[(SQLite)]
```

| Source under `src/Qyokala.Server` | Responsibility |
| --- | --- |
| `Program.cs`, `ServerOptions.cs` | CLI, lifecycle, option validation, and shutdown. |
| `HttpBootstrap.cs` | HTTP contracts with the JSON casing expected by the client. |
| `Transport/Session.cs` | X25519, BLAKE2b, AES-GCM, sequences, heartbeats, and UDP replay handling. |
| `Transport/Gate.cs` | Listeners, deadlines, connection limits, routing, and JSONL. |
| `Protocol/Catalog.cs`, `Wire.cs`, `Message.cs` | Build hashes/schemas, protobuf codec, and bounded envelopes. |
| `Gameplay/GameApplication.cs` | Login/map state machine, characters/teams, and transactional dispatch. |
| `Gameplay/Quests.cs` | Quests, actions, variables, tracking, and notifications. |
| `Gameplay/Startup.cs` | Initial state and transactionally merged settings. |
| `Gameplay/State.cs`, `Social.cs` | Local chat, conversations, and bot command routing. |
| `Gameplay/Economy*.cs` | Wallets, materials, native instances, crafting, gems, growth, and transactional rewards. |
| `Gameplay/OwnedAttributeContent.cs` | Build-validated numeric attribute profiles and composition. |
| `ContentCommands.cs` | Read-only C# content coverage audit. |
| `Gameplay/WorldPosition.cs` | Map positions and verified checkpoint transforms. |
| `Gameplay/Content.cs`, `Features.cs` | Build-specific content and additional feature handlers. |
| `Storage/ProfileStore.cs`, `DatabaseCommands.cs` | SQLite, transaction savepoints, status, and backups. |

`server/` contains data: descriptors, command IDs, the catalog, build profiles, declarative contracts, and the SQL schema. The legacy Python backend and one-time migration tools were removed after the C# migration. Committed [reference fixtures](../tests/Fixtures/README.md) remain self-contained; C# neither imports nor executes Python.

`src/Qyokala.ClientTools` is a separate BCL-only C# console tool for read-only
installation validation and preparation of local manifests/key files. It is
not loaded by the gameplay server. Its shared build identity is copied from
the native `BuildProfile.h`; it has its own synthetic filesystem/key tests.
No Python source remains in the repository.

Login states are `connected → account → role → map_ready → entered`. Map requests validate the role, map, and phase. Teams must reference owned character instances. UDP locations are accepted only after entering the world and must match the session map. Unreal Engine coordinates use centimeters with Z up; scene rotations use pitch/yaw/roll in degrees.

Networking is asynchronous. Access to the single SQLite connection is serialized through `ProfileStore.Sync`; readers close before queries return snapshots. Application requests use transactions and nested savepoints. Settings are validated after merging and before committing. Local limits are 16 connections, a 45-second TCP deadline, 4 MiB frames, and a 64-packet UDP replay window.

The handshake generates fresh session keys. AES-GCM validates AAD and sequence values before advancing the receive counter. Authenticated UDP duplicates receive the same cached acknowledgement. Session disposal is serialized with UDP processing.

Manifests verify descriptor/command/content hashes and build identity. Owned-character profiles cover the client's 30 templates and 86 authored level/break combinations; equipment/motive contributions are independently checked against native-function reference combinations. Values use integer ratios of `1e-4`. Unsupported upgrade states remain gated. Native battle rows and temporary story profiles retain their separate manifests. See [economy implementation and limits](ECONOMY.md).

Logs include commands, schemas, present fields, repeated-element counts, result codes, transport events, and internal exception stacks. Chat payloads, passwords, tokens, and session private keys are not printed. Unsupported operations, requests without handlers, and internal exceptions remain distinct.

Pinned dependencies: [BouncyCastle.Cryptography 2.6.2](https://www.nuget.org/packages/BouncyCastle.Cryptography/2.6.2), [Google.Protobuf 3.33.5](https://www.nuget.org/packages/Google.Protobuf/3.33.5), [Microsoft.Data.Sqlite 10.0.10](https://www.nuget.org/packages/Microsoft.Data.Sqlite/10.0.10), and [SQLitePCLRaw.bundle_e_sqlite3 3.0.2](https://www.nuget.org/packages/SQLitePCLRaw.bundle_e_sqlite3/3.0.2). Native SQLite packages are locked separately to avoid the older native dependency rejected during restore validation.
