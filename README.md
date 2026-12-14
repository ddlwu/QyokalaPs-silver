# QyokalaPs-silver

A local Silver Palace private-server backend in **C# / .NET 10**, with a **C++20 / x64 DLL** connection adapter. HTTP bootstrap, encrypted TCP/UDP gateways, gameplay handlers, and SQLite run in one backend process. The backend runtime does not invoke Python or another server executable. This repository includes server and adapter source code and interoperability metadata; game files and gameplay mods are excluded.

Reference client build: **1.0.1.1**, executable SHA-256 `a100d60c3fd46452060778bcb6931c290382a3a83080717ee4e717eebcda0b45`. Other builds have not been verified.

## Build and run

Tested environment: Windows 11 x64 and .NET SDK **10.0.302**. Dependencies are pinned in `packages.lock.json`.

```powershell
git clone https://github.com/lvmqay/QyokalaPs-silver.git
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

- X25519 handshake, BLAKE2b KDF, AES-GCM, TCP sequences, the UDP replay window, and TCP/UDP clocks follow the reference build's protocol.
- Account/role/map flows, the level-1 male protagonist, teams, initial state, module/custom settings, quests/actions/variables/tracking, inventory, and the chat bot run in C# with SQLite.
- Python saves use the same tables and protobuf BLOBs. C# opened a copy of an existing save without resetting its stored quest step or changing the original save.
- New profiles start on the Airship with quest `10001`, type `1`, according to the content catalog. Existing profiles do not receive a story reset.
- C# validation passed **500 assertions**, including **117 synthetic reference exchanges**, version-prefixed native HTTP requests, encrypted TCP/UDP sockets, SQLite rollback, and database reopening.
- The staging client logged in, loaded the male protagonist, and continued its quest using the C# backend.

**The official campaign remains incomplete.** DLL integration has logged in and entered the prologue map without patching official game payloads or copying 8.7 GB of resources. Savepoint unlock/sync still return unsupported errors. Encrypted battle data, boss spawning, complete subtitles, and some resources remain unavailable. `/battle` supports an older staging-client extension; it does not provide complete native combat. `/give all` fills ordinary inventory according to `HoldLimit`, rather than granting every equipment or progression entry.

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

Complete adapter source is available in [`client_bridge/`](client_bridge/), including CMake, native dependencies, tests, build metadata, and the resource manifest. The adapter connects the client to the local backend and mounts resources already installed on the user's PC. NoClip, ESP, ImGui, and other gameplay mods are excluded.

For the first build, install **Visual Studio with Desktop development with C++**, the Windows SDK, and CMake. The tested native environment is Visual Studio 18 / MSVC 19.51 x64. From the repository root:

```powershell
.\Build-ClientBridge.cmd
```

The script discovers CMake, builds the DLL and connector, runs three native tests, and installs the package to `client_bridge/package/`. The small manifest is installed automatically. Python is not required to build or run the client. Game files and resources are not copied. A failed build stops the remaining steps. See the [adapter README](client_bridge/README.md) for manual commands and build limitations.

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

Tests use temporary databases and ephemeral ports. The obsolete Python backend, duplicate database CLI, and one-time migration scripts have been removed from the current source tree. The 117 committed reference exchanges remain available without a Python runtime; see [fixture provenance](tests/Fixtures/README.md). Database administration uses the C# `db` commands documented in [DATABASE.md](docs/DATABASE.md).

The only remaining Python source is the optional [archive verification helper](client_bridge/scripts/prepare_installed_content.py). It checks the installed build and 79 archive hashes independently before a game session. CMake already installs the manifest, and the DLL performs its own validation, so Python is not required for server/client builds, C# tests, database administration, or gameplay startup.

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
- The commercial rights of the **Original Developer, `lvmqay (Qyokala)`**, remain reserved for code they own or have sufficient commercial permission to use. Fork authors and contributors do not automatically receive that exception, and third-party contributions are not automatically commercially available to the Original Developer.

This is not AGPL/GPL or an OSI-approved open-source license. This summary does not replace the [complete terms](LICENSE).

The project license does not relicense dependencies, the game or its assets, or material reconstructed/extracted from the client. `server/protocol/` and `server/content/` are excluded from the project license grant unless a file is separately and expressly identified as covered. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for scope and dependency details.

Original connection-adapter code is also covered by the project license. Client-derived build metadata and native dependencies retain their respective exclusions and notices. Source publication preserves the agreed community license.
