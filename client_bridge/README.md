# Qyokala Client Bridge 0.1

Current server and preparation commands use Rust. The original map-entry results below are historical predecessor-backend evidence. The latest Rust session reached the native login screen displaying Qyokala Rust (experimental); this does not establish map entry or full campaign parity. Source INI/default port: 31280.

## Simple explanation

This adapter connects the supported game to the local Rust backend on HTTP port 31280.
Think of the game as a hotel: the launcher opens the door, the DLL directs guests
to local reception, and the backend handles login, character data, and map entry.
Resources are supplies already in the warehouse; the engine receives a list of
existing archives so it can use them directly.

Historical adapter validation against the predecessor backend followed this sequence:

1. `QyokalaConnect.exe` checked the game build hashes and localhost backend.
2. The watcher identified the official launcher, wrapper, and game process chain.
3. The watcher loaded the DLL into the game and started its initialization worker.
4. The DLL changed connection configuration in memory and waited for validated engine functions.
5. The engine accepted 79 archives at their original installation paths, without resource copies.
6. After shader compilation, login and prologue map entry completed through C#.

The DLL remains loaded until the game exits. Close the game to end its session
effects. The engine can still write its normal caches, configuration, and logs;
the adapter does not write game payloads. SHA-256 checks on 147 core files
outside `Saved` found no changes. Subtitles and some gameplay handlers remain
incomplete; map entry does not establish a complete campaign.

Adapter source is published alongside the backend under `client_bridge/`.
Gameplay mods such as NoClip, ESP, and ImGui are excluded. Original code uses the
[Qyokala Community License 1.0](../LICENSE); client metadata and dependencies
retain the exclusions described in the [notices](THIRD_PARTY_NOTICES.md).

Experimental C++20 x64 adapter for the Rust backend. The 2026-12-14 installed-content
test mounted 79 existing archives without resource copies, completed shader
compilation, logged in to the local C# gate, and displayed the prologue map with
UID 1337, the player character and NPCs. Gate entry/finish responses returned
success for map 205001001001. This validates prologue map entry through the DLL;
it does not establish complete quests, subtitles, combat or city/open-world
content. Translation fallback messages are still visible in the map.

The adapter changes two native configuration functions for its process lifetime.
It does not write game payload, edit hosts/proxy/firewall, add gameplay features,
patch certificate validation or modify anti-cheat. It has no hot-unload feature;
close the game to remove its runtime hooks.

`QyokalaConnect.exe` checks the local backend, target build and access to the
game's existing Saved data. If Windows requires administrator access it requests
UAC consent. In `--game` mode it creates its own game process, resumes its loader,
verifies the mapped system loader, loads only the adjacent
`QyokalaClientBridge.dll`, verifies its exported worker entry in the mapped DLL,
starts that worker, and waits for the DLL's verified-ready event. Failed
initialization stops that newly created process. It does not attach to arbitrary
running PIDs.

The `--attach-official` mode accepts only a unique running child with the
verified `SilverPalaceLauncherGlobal.exe` → `SilverPalaceClient.exe` → target
game process chain. It also verifies the expected install paths and executable
hashes before loading the same DLL. An attachment failure leaves that official
game session open. This mode is intended for the game started with the visible
“Start Game” button in the official launcher.

## Build and offline checks

Requirements: Windows x64, MSVC C++20, CMake 3.25 or newer. This workspace uses
CMake 4.3.1-msvc1 and Visual Studio 18. No network dependency download is required.

For the simpler build flow, run `Build-ClientBridge.cmd` from the repository root.
It discovers CMake, builds and tests the source, then installs the package.
For a manual build, run these commands from `client_bridge/`:

```powershell
cmake -S . -B build -G "Visual Studio 18 2026" -A x64
cmake --build build --config Release
ctest --test-dir build -C Release --output-on-failure
cmake --install build --config Release --prefix package
```

CMake installs `Qyokala.InstalledContent.tsv` from the tested build manifest.
It contains only relative paths, sizes, and hashes; the DLL validates local
archives before mounting them.

An optional Rust archive check is available from the repository root:

```powershell
.\Prepare-ClientContent.cmd installed --install "<install>" --check-only
```

`<install>` is the directory containing `SilverPalaceClient.exe` and the
`SilverPalace` subdirectory. The tool checks the build and 79 archive hashes
against `manifests/prologue-1.0.1.1.tsv`. Without `--check-only`, it writes a
small manifest to `client_bridge/package/`. Game files are read only. If a hash differs, stop
using the old manifest and update metadata from research on the actual build.

The CRT and MinHook are linked statically. The package contains the launcher, one
bridge DLL, a local-server INI, the archive manifest and notices. The Rust backend
remains separate. From the repository root, run `Start-Private-Server.cmd`,
open the official launcher with the game still closed, then run
`Start-Private-Client.cmd`. The helper requests the installation directory,
checks the connection, and starts the watcher. It does not automatically start
or stop the backend.

```powershell
.\package\QyokalaConnect.exe --describe
.\package\QyokalaConnect.exe --check "<install>\SilverPalace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe"
```

Only after the game repair/update has completed, the local backend is running,
and file compatibility checks pass:

```powershell
.\package\QyokalaConnect.exe --game "<install>\SilverPalace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe"
```

For an existing game session started through the official launcher:

```powershell
.\package\QyokalaConnect.exe --attach-official "<install>\SilverPalace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe"
```

For a launcher that is open before the game starts, run the watcher first.
Approve Windows UAC if prompted, then press “Start Game” in the official
launcher within ten minutes:

```powershell
.\package\QyokalaConnect.exe --watch-official "<install>\SilverPalace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe"
```

To repeat the successful flow, start the C# backend, open the official launcher,
run `--watch-official`, approve UAC if requested, then click **Start Game**.
Wait for shaders to finish and select **Login Online** in the local menu.
`--watch-official` is the tested path; direct `--game` startup remains experimental.

`--check` validates disk identities and local HTTP only. It does not prove the
client has materialized native functions, asset mounting works, or login/map
loading succeeds. The launcher rejects unverified loader mappings and mismatched
native prefixes instead of calling guessed addresses. A direct client launch
has so far exited before the reflection functions initialized. The same
non-elevated launch without the DLL exited with code 999 because game Saved
data was inaccessible. An elevated launch removed that access error but the
direct client still exited with code 0 before bridge readiness. The first
official launcher child test confirmed DLL loading, but the DLL worker did not
signal readiness or write diagnostics. The worker is now started explicitly
after module and export-prefix verification. The first bootstrap-only test
reached the HTTP endpoints but remained on the blue loading artwork. The
installed-content test in PID 5520 then accepted all 79 manifest archives,
completed shader compilation and displayed the prologue map. See
[docs/VALIDATION.md](docs/VALIDATION.md) for the runtime evidence summary.

## Maintenance boundaries

- `BuildProfile.h`: all build-dependent RVAs, prefixes and file identities.
- `build-profile-provenance.json`: derivation, native string ownership and limits.
- `Policy.cpp`: exact local-session configuration rules.
- `Hooks.cpp`: native hook fallback; trampoline retention on failure.
- `Reflection.cpp`: guarded Unreal reflection dispatch and string ownership.
- `Platform.cpp`: SHA-256, bounded native reads, module/range/prefix validation.
- `DllMain.cpp`: exported initialization worker, ready/failed events and module retention.
- `Connect.cpp`: target-only startup and local HTTP check.
- `InstalledContent.cpp`: validates a bounded manifest and asks the game's normal
  pak manager to mount existing installed archives from its configuration callback.
  A validated ProcessEvent hook retries readiness on the same callback thread;
  a temporary binding failure makes no mount call and can be retried.

The installed-content manifest is installed from the committed build template.
The optional Rust preparation CLI validates the same metadata against the installation.
The manifest contains relative paths, archive sizes and SHA-256 hashes, and
copies no resource files. It describes 79 existing base/prologue archives and is
installation-specific; it must be regenerated after a resource update. The
component retains the engine's archive acceptance and encryption checks and
The legacy template registers no keys. For the complete installed set, the
[private resource preparation flow](../docs/RESOURCE-KEYS.md) registers only
operator-supplied nonzero GUID keys. `CONTENT_MOUNT_ACCEPTED` records a native successful return;
it does not establish that a particular map or subtitle loaded.
`CONTENT_MOUNT_REJECTED` and `CONTENT_MOUNT_UNAVAILABLE` keep rejected/unknown
paths visible in diagnostics.

The native ABI was derived from saved runtime instructions. GetIniConfig consumes
filename, section and key input strings; their identities are captured before
the original call. Reflection dispatch changes the function slot only after
checking its expected target and output capacity. Synthetic tests exercise
both native and reflection paths, but do not establish that either path works
in the live client.

Logs go to `%LOCALAPPDATA%\QyokalaPS\ClientBridge\Logs\<pid>.jsonl` and exclude
credentials, resource keys, full request bodies and official login tokens.

The component mounts existing resources through the game's normal pak manager.
It can register operator-supplied resource keys from an ignored local manifest. Complete
subtitle/dialog content, unsupported gameplay handlers and other encrypted
resource groups remain outside the verified result.

The client bridge is separate from the gameplay mod project. Its complete source
is included in this repository; game payload, player saves, runtime captures and
gameplay mods are excluded. Build compatibility is limited to the verified profile.
