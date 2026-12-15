# QyokalaPs-silver

The new backend is native **Rust**, using **Hyper HTTP/1.1** directly with Tokio
and per-username SQLite profiles. Economy, configurable gacha, Motive/character
progression, battle registration and encrypted attributes, configured quest
actions, map travel and menu handlers now have Rust implementations. It does
not launch .NET or forward gameplay to C#.

The migration is still **experimental**: unrecovered quest operations and
unavailable subsystems remain explicitly gated, and live-client parity has not
been verified. Handler coverage and passing backend tests do not establish a
complete playable campaign. See [parity and limits](docs/RUST-PARITY.md) and
[executed checks](docs/RUST-VALIDATION.md).

Build and run the isolated Rust backend:

```powershell
cargo test --workspace --locked
cargo build --release --locked -p qyokala-server
.\Start-Rust-Server.cmd --experimental-gate-port 31214
```

HTTP is `127.0.0.1:31280`; the explicit experimental native gateway is
`127.0.0.1:31214` (TCP and UDP). Open `http://127.0.0.1:31280/login` to review
account creation and tutorial choices. The authored native login controller
extension has not been deployed in-game. Without the gateway argument,
`/server_info` advertises no gameplay server.

[Rust setup and maintenance](docs/RUST-MIGRATION.md) explains profiles,
configuration, commands, content auditing and diagnostics. Original game files
and gameplay mods are excluded from this repository.

The retained **C# / .NET 10** backend and **C++20 / x64 DLL** connection adapter
provide the historical implementation and client-integration reference.
The sections below describe that legacy deployment. Its existing launcher is
preserved while Rust live-client integration is verified.

Reference client build: **1.0.1.1**, executable SHA-256 `a100d60c3fd46452060778bcb6931c290382a3a83080717ee4e717eebcda0b45`. Other builds have not been verified.

## Legacy C# build and run

Tested environment: Windows 11 x64 and .NET SDK **10.0.302**. Dependencies are pinned in `packages.lock.json`.

```powershell
git clone https://github.com/qyokala-dev/QyokalaPs-silver.git
cd QyokalaPs-silver
dotnet restore QyokalaPs-silver.slnx --locked-mode
dotnet build QyokalaPs-silver.slnx -c Release --no-restore
.\Start-Private-Server.cmd
```

The launcher uses the published executable when available; otherwise, it runs the C# project with `dotnet run`. To start the project directly:

```powershell
dotnet run --project src/Qyokala.Server -c Release -- --database server/state/offline.sqlite3
```

Keep the terminal open. **Ctrl+C** shuts down services, connections, and the database. Defaults:

| Service | Address |
| --- | --- |
| HTTP bootstrap | `http://127.0.0.1:31080/query_client_url` |
| TCP/UDP gateways | `127.0.0.1:30000–30060` |
| Advertised gateway | `127.0.0.1:30014` |
| SQLite | `server/state/offline.sqlite3` |

To publish a self-contained Windows server that requires neither Python nor a separately installed .NET runtime on the destination PC:

```powershell
dotnet publish src/Qyokala.Server -c Release -r win-x64 --self-contained true -o publish/win-x64
.\Start-Private-Server.cmd
```

Distribute the entire publish directory, including `data` and native libraries. The executable alone is insufficient. The launcher in the repository root uses `publish/win-x64`.

## Scope and status

The [main-menu backend audit](docs/MENU-AUDIT.md) covers every tile in the
17-menu screenshot. The new source includes Phase Plan (52 targets/8 stages),
achievement rewards (265 definitions/21 groups), Store catalogs (42 products)
and static purchases, changed-progress notifications, and Detective Talents
upgrades and persistence (45 nodes / 78 levels). See [world skills](docs/WORLD-SKILLS.md). Unknown conditions, timed stock, payment paths and
unrecovered skill effects remain gated. Backend validation is separate from
manual UI testing. The [world mechanics continuation](docs/WORLD-MECHANICS.md)
adds persistent environment time, vehicle ownership and parallel-map returns.
The [case system](docs/CASES.md) adds 28 owned cases, 221 clues, native deduction,
publication, checkpoint backtracking and transactional rewards. Its quest
bindings are derived from this build; complete story/UI parity remains pending.

[Native fast travel and story-position recovery](docs/FAST-TRAVEL.md) now
preserve the observed werewolf-to-open-world handoff instead of respawning at
the distant map default. `/unlock all` records 92 teleport points, 240 savepoints,
20 subregions and admitted logical maps using verified physical levels. Point travel,
loading retries and reconnect preserve native spawn selectors. Unknown physical
levels and unimplemented gameplay systems remain gated; no official file edit
or resource copy is required for this backend update.

[Area-transition recovery](docs/AREA-TRANSITIONS.md) preserves the entry position
when leaving an unfinished parallel-world quest and retains scoped re-entry
permission. Native exposure initialization now supplies complete authored
monster battle pools for eleven of twelve city subregions. One missing pool
and the repeated "maximum length" popup remain unresolved. These changes
were developed separately from the recording session; live UI checks remain
separate from backend verification.

[Motive Amplify](docs/MOTIVE-AMPLIFY.md) now handles native EXP items and
material cards, exact level costs, saved growth and upgraded owner attributes.
Gacha duplicate rewards that exceed an awakening stack's cap use a durable,
explicitly local overflow reserve; `/gacha overflow` shows pending items and
`/gacha claim` retries delivery when room is available. These fixes still
require a new manual gameplay session.

[Duplicate progression](docs/DUPLICATES.md) extends this to native Motive
refinement, all authored breakthrough costs and base-card decomposition, with
30,624 matching-client attribute profiles. Locked/equipped source cards,
souvenirs and invalid saved states are protected. Developed-card decomposition
remains gated; this is not a claim that every game mechanic is complete.

- X25519 handshake, BLAKE2b KDF, AES-GCM, TCP sequences, the UDP replay window, and TCP/UDP clocks follow the reference build's protocol.
- Account/role/map flows, characters/teams, module/custom settings, quests/actions/variables/tracking, native wallets and instance inventories, crafting, and the chat bot run in C# with SQLite. See [economy and quest rewards](docs/ECONOMY.md).
- Earlier saves use compatible tables and protobuf BLOBs. C# opened a copy of an existing save without resetting its stored quest step or changing the original save.
- New profiles start on the Airship with quest `10001`, type `1`, according to the content catalog. Existing progress is preserved; an interrupted battle-wait step with an authored failure checkpoint replays that encounter on the next login.
- The current source build passed the complete bundled suite and **2,269 assertions with a private city-save backup**. The 117 historical exchanges replay with explicit corrections for implemented economy, battle, energy, feature, tutorial and query behavior. Coverage includes 400 native status-response contracts, 106 parameterless initialization chains, encrypted TCP/UDP sockets, authenticated reconnect, character/team changes, progression costs, native fast travel, gacha transactions, case deduction/rewards, letters, quest restrictions, scene transforms, native affinity gifts/quotas/rewards, early parallel-world exits, exposure pools and reopening. Routing coverage does not mean those gameplay features are implemented. Private fixtures and saves are not distributed; see [validation evidence](docs/VALIDATION.md), [response flows](docs/RESPONSE-FLOWS.md), and [native affinity](docs/AFFINITY.md).
- The staging client logged in, loaded the male protagonist, and continued its quest using the C# backend.

**The official campaign remains incomplete.** DLL integration has reached the city without patching official game payloads or copying 8.7 GB of resources. Savepoint/teleport handlers now have native point validation, persistence and reconnect-safe map entry; these new handlers await manual game testing. Complete subtitle coverage and later quest/map progression remain unverified or unfinished. `/battle` supports an older staging-client extension; it does not provide complete native combat. `/give all` grants supported stacks, native currency balances, equipment/motive instances, and supported character/recipe/costume unlocks. It reports gated effects and does not implement every progression system. The [gameplay systems guide](docs/GAMEPLAY-SYSTEMS.md) distinguishes implemented handlers, local admin shortcuts and missing data. Live UI/gameplay verification remains pending.

The [C# content audit](docs/ECONOMY.md#audit-and-verification) inventories 3,485 item definitions and 964 quest definitions.
Its [latest coverage report](docs/content-coverage-affinity-20261215.json) records 2,945 grantable and 540 gated definitions.
Twelve of the previous 22 pending quest-action types now have derived handlers: **27 types are handled and 10 remain gated**.
All 24 derived mappings still await gameplay verification. The audit separately counts actions actually referenced by steps.
See [quest continuation](docs/QUEST-CONTINUATION.md) and [native affinity](docs/AFFINITY.md) for implemented behavior and missing evidence.
Affinity includes 19 acquaintances, 27 gifts, 190 level rows, real gift costs, fixed rewards and dedicated quest quotas.
Return-gift behavior remains gated; appointments, assistants and memoir progression are incomplete.
`/give all` tops up currencies to 1,000,000 per type and materials to 999, preserving higher balances.
Category commands are `/give all characters`, `/give all weapons`, `/give all currency [target]`, and `/give all costumes`.
Supported vehicle skins are included. `/reputation max` is an explicit local team/world-level shortcut;
`/character max`, `/talent max`, `/constellation max`, `/stamina max`, and `/unlock all` are documented in the [systems guide](docs/GAMEPLAY-SYSTEMS.md#admin-commands).
`/unlock all` also supplies authored case/clue ownership without completing case stories. `/wallet` reports native balances.

The [C# Revelation engine](docs/GACHA.md) now starts with seven banners using **explicitly local, configurable private-server rules**: base SSR/SR/R weights of 1%/9%/90%, hard guarantees at 80/10 draws, and one/ten item-21100002 tickets per single/ten-pull. These are not official probabilities, costs or scheduling rules. Edit `server/gacha-private-defaults.json` before building, edit its published `data` copy before startup, or select an override with `--gacha-rules`. `--no-gacha` disables draws. The bot's `/gacha rules` command describes actual configured weights. Native award payloads and retry-safe transactions pass backend tests; manual game animation checks remain pending.

[City Events and Agenda](docs/CITY-EVENTS.md) now supply 15 authored activity entries, persistent daily sign-in state, and the native Abyss preview with three definitions and 24 unplayed layers. Availability/reset behavior is labelled as local policy in `server/content/events_policy.json`. Activity 1001's day-7 vehicle-skin reward is supported; claims are atomic and idempotent. Abyss combat remains unavailable. Patrol cluster IDs are known, but their installed payloads omit position/rotation; open-world spawning remains blocked on those inputs.

The current battle handlers reply to encounter registration and send context-bound encrypted attribute data for eleven recovered official rows, including the missing boss row `15`. Native-format checks and genuine captured ciphertext comparisons pass. The [prologue story temporary team](docs/TEMPORARY-TEAMS.md) now activates with both authored members and preserves protagonist gender. Other temporary-team sources and later maps remain incomplete. Read-only observation also recorded the official city, Mind Palace, and subsequent story map transitions. See [BATTLE-RESEARCH.md](docs/BATTLE-RESEARCH.md).

The user has now completed the prologue boss in the private session, and the backend recorded a successful battle result. The subsequent grave-scene stall was traced to rejected map travel. [Story map transitions](docs/STORY-MAP-TRAVEL.md) now follow the installed quest destinations. Resuming the accepted destination after restart has reached city map 211001001001, completed the prologue, and activated introduction scenario 20025. The earlier in-session switch still needs investigation; subtitle coverage and later city progression remain under user testing. This is not a complete-campaign claim.

On **December 14, 2026**, the per-session DLL adapter mounted **79 of 79 archives** directly from the installation, completed shader compilation, and displayed the player and NPCs in prologue map `205001001001`, UID `1337`. The backend recorded successful login and map entry/finish responses, and the user confirmed success. SHA-256 checks found no changes to **147 official core files outside `Saved`**. Some subtitles still display `TransInfo` fallbacks. See [CLIENT-CLEAN.md](docs/CLIENT-CLEAN.md) and [VALIDATION.md](docs/VALIDATION.md) for evidence and limitations.

## How the game connection works

Think of the game as a hotel. The official launcher opens its doors, the DLL guides arriving guests, the C# backend acts as reception, and SQLite holds the guestbook. Game resources are supplies already stored in the hotel's warehouse.

1. **The official launcher starts the game.** The adapter watcher verifies the build and identifies the game process created by that launcher.
2. **The DLL loads into the game process's memory.** It redirects the initial service configuration to localhost for that session. The C# bootstrap then advertises the local TCP/UDP gateway.
3. **Resources are registered at their existing locations.** The manifest contains relative paths, sizes, and archive hashes. The DLL waits for validated engine functions, then mounts archives through the game's normal pak manager. It does not copy 8.7 GB of resources into another profile.
4. **C# serves the gameplay session.** The backend handles the handshake, login, character data, implemented quest operations, and map entry. Server-state changes are persisted in SQLite.

The initial empty blue screen occurred because resources had not been mounted. Native-function validation ran too early, and the previous code stopped retrying. The fix preserves the “not ready yet” state and retries from a game callback on the appropriate thread. The engine subsequently accepted all 79 archives, allowing the UI and map to load.

The adapter does not write patches to official EXE, DLL, or archive files. The game can still write its normal caches, configuration, and logs. In-memory hooks end when the game process exits. Different builds require matching metadata and validation; changing a version number alone is insufficient.

## Run the client with the adapter package

An experimental [launch without UAC](docs/NO-UAC-CLIENT.md) keeps SDK/cache data
in a separate writable directory and runs the installed wrapper with the
caller's existing token. This path has entered the prologue map against C#;
its gameplay and browser limitations are documented separately.

Complete adapter source is available in [`client_bridge/`](client_bridge/), including CMake, native dependencies, tests, build metadata, and the resource manifest. The adapter connects the client to the local backend and mounts resources already installed on the user's PC. NoClip, ESP, ImGui, and other gameplay mods are excluded.

For the first build, install **Visual Studio with Desktop development with C++**, the Windows SDK, and CMake. The tested native environment is Visual Studio 18 / MSVC 19.51 x64. From the repository root:

```powershell
.\Build-ClientBridge.cmd
```

The script discovers CMake, builds the DLL and connector, runs five native tests, and installs the package to `client_bridge/package/`. The small manifest is installed automatically. Game files and resources are not copied. A failed build stops the remaining steps. See the [adapter README](client_bridge/README.md) for manual commands and build limitations.

Once the package is ready:

1. Run `Start-Private-Server.cmd` and wait for `SERVER_READY`.
2. Open the official Silver Palace launcher with the game still closed.
3. Run `Start-Private-Client.cmd` and enter the installation directory containing `SilverPalaceClient.exe`. The script checks the build and backend, then starts the watcher.
4. Approve UAC if Windows requests it, then click **Start Game** in the official launcher within ten minutes.
5. Wait for shader compilation if shown, then select **Login Online** in the local menu. The verified result is entry into the prologue map through the C# backend.

You can also pass the installation directory as an argument:

```powershell
.\Start-Private-Client.cmd -GameDirectory "<install>"
```

Direct connector commands, run from the package directory:

```powershell
.\QyokalaConnect.exe --check "<install>\SilverPalace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe"
.\QyokalaConnect.exe --watch-official "<install>\SilverPalace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe"
```

`<install>` is the directory containing `SilverPalaceClient.exe` and the `SilverPalace` subdirectory. The adapter package requires `QyokalaConnect.exe`, `QyokalaClientBridge.dll`, `Qyokala.ClientBridge.ini`, and `Qyokala.InstalledContent.tsv` together outside the game installation. `--check` verifies file identities and backend HTTP only; gameplay success must be observed in the game and logs.

To return to a normal session, close the game and local watcher before starting the game through the official launcher. Backend saves remain in SQLite. Adapter logs are stored at `%LOCALAPPDATA%\QyokalaPS\ClientBridge\Logs\<pid>.jsonl`.

## Tests and documentation

```powershell
dotnet run --project tests/Qyokala.Server.Tests -c Release
```

The complete bundled suite passed using temporary databases and ephemeral ports; the latest private-fixture run passed 2,269 assertions.
The 117 committed reference exchanges are self-contained; see [fixture provenance](tests/Fixtures/README.md).
Database administration uses the C# `db` commands in [DATABASE.md](docs/DATABASE.md).
Schema 12 adds a durable gacha duplicate-reward reserve, retaining native affinity quotas, world skills, cases, vehicles and objectives. Native analytics IDs no longer deduplicate separate draws.
Keep a backup before upgrading an existing save. Tutorial state and rewards persist in the unlock and receipt tables.
Authenticated transport resumption retains disconnected sessions for two minutes and requires a fresh login after a backend restart;
see [session repair](docs/SESSION-REPAIR.md). Use the [response-flow audit](docs/RESPONSE-FLOWS.md) when adding menu initialization or activity endpoints.

The source tree contains no Python scripts. The optional [C# client preparation CLI](src/Qyokala.ClientTools/README.md) verifies the installed build and archives, prepares manifests, and validates an operator-provided private key catalog. It replaces the former preparation helpers without copying game resources:

```powershell
dotnet run --project src/Qyokala.ClientTools -c Release -- installed --install "<game installation>" --check-only
dotnet run --project src/Qyokala.ClientTools -c Release -- resources --install "<game installation>" --keyring "<private verified key catalog>"
dotnet run --project tests/Qyokala.ClientTools.Tests -c Release
```

Generated keys and package output are local and ignored by Git. The resource-key catalog is not distributed. The client-tool tests passed 20 assertions; local read-only preparation hashed 695 installed PAKs and validated coverage for 579 dynamic key GUIDs without copying resources. Third-party native dependencies are marked as vendored for GitHub language statistics; original C++ adapter source remains classified as C++.

- [Running the server](docs/RUNNING.md)
- [Database integration and backups](docs/DATABASE.md)
- [C# architecture](docs/ARCHITECTURE.md)
- [Validation evidence and limitations](docs/VALIDATION.md)

## License

Covered original code uses the **Qyokala Community License 1.0**, a custom source-available license identified as `LicenseRef-Qyokala-Community-1.0`. The authoritative text is in [LICENSE](LICENSE); explanations and examples are in the [license guide](docs/licensing/README.md).

- Noncommercial use, modification, and distribution are permitted under the license.
- Distributed forks must include complete source. Network operators must provide complete source for the version actually running, including changes and build instructions, under the same license.
- Voluntary donations without benefits are permitted. Donations cannot be required for access or exchanged for VIP status, items, features, priority, or promised benefits.
- Other parties are not authorized to sell builds, access, accounts, subscriptions, items, or hosting based on the project, or monetize it through advertising, paid sponsorships, or affiliate arrangements.
- The commercial rights of the **Original Developer, `qyokala-dev (Qyokala)`**, remain reserved for code they own or have sufficient commercial permission to use. Fork authors and contributors do not automatically receive that exception, and third-party contributions are not automatically commercially available to the Original Developer.

This is not AGPL/GPL or an OSI-approved open-source license. This summary does not replace the [complete terms](LICENSE).

The project license does not relicense dependencies, the game or its assets, or material reconstructed/extracted from the client. `server/protocol/` and `server/content/` are excluded from the project license grant unless a file is separately and expressly identified as covered. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for scope and dependency details.

Original connection-adapter code is also covered by the project license. Client-derived build metadata and native dependencies retain their respective exclusions and notices. Source publication preserves the agreed community license.
