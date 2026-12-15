# Local client with official game payloads preserved

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

## Current method: a per-session DLL adapter

On December 14, 2026, the game started through the official launcher logged in to
the C# backend and displayed the prologue map using a separate DLL adapter.
The DLL registered 79 archives already present in the installation. This path
does not use the older profile containing 8.7 GB of copied resources.

The flow is build verification, DLL loading into the official launcher's child
game process, in-memory bootstrap redirection to localhost, mounting original
resources, shader compilation, login, and map entry. Mount functions are not
called before they are ready; validation retries from a game callback on the
appropriate thread. The manifest contains only relative paths, file sizes, and
hashes. The engine retains its normal archive checks, and the adapter registers
no new resource keys.

Logs show all 79 archives accepted without rejection. C# returned `result=0`
for map `205001001001` entry and finish. The male protagonist, NPCs, stairs, and
quest markers appeared with UID `1337`; the user confirmed success. SHA-256
hashes of 147 core files outside `Saved` remained identical. Subtitles,
savepoints, battle, and city content remain incomplete; see
[VALIDATION.md](VALIDATION.md).

### Repeat the test

1. Start the backend and wait for `SERVER_READY`.
2. Open the official launcher with the game still closed.
3. From the local adapter package, run `QyokalaConnect.exe --check <client.exe>`,
   then `QyokalaConnect.exe --watch-official <client.exe>`.
4. Approve UAC if requested, click **Start Game** within ten minutes, wait for
   shader compilation, and select **Login Online** in the local menu.

Quote paths containing spaces. The full executable path and example commands
are in the [README](../README.md#run-the-client-with-the-adapter-package).
Adapter source is available in [`client_bridge/`](../client_bridge/). Run
`Build-ClientBridge.cmd` once to prepare the package, then use
`Start-Private-Client.cmd` from the repository root. Generated binaries, game
files, and gameplay mods are not committed to Git.

Adapter logs are stored at
`%LOCALAPPDATA%\QyokalaPS\ClientBridge\Logs\<pid>.jsonl`.
Useful markers include `CONTENT_MANIFEST_READY`, `OFFICIAL_BRIDGE_READY`,
and `CONTENT_MOUNT_FINISHED`, followed by login/map schemas and results in
the C# log. `CONTENT_BINDINGS_WAITING` records the observed RVA, memory
protection, and instruction prefix; mismatched addresses are not used.
Bindings may be unavailable before readiness, which does not prove that
mounting has succeeded.

Close the game to end session hooks; the adapter does not support hot-unload.
Stop the local watcher before starting a normal official session. The game may
still write its normal caches, configuration, and logs to its runtime directory.

## Historical copied-resource profile

An earlier integration used a profile outside the official installation. It
contained independent file copies, rather than hard links or junctions, and one
additional configuration package containing exactly two INIs. That profile had
no injector, mod DLL, additional gameplay scripts, or binary patches.
**The user confirmed map entry and movement; subtitles remained problematic.**
This was neither a client without additional configuration nor a complete
official campaign.

## Separate-profile test

Copies of 398 files, totaling 8,704,335,091 bytes, were verified against their
local source files. The C# launcher's full check verified 383 EXE/DLL/archive
hashes and their source counterparts. This establishes equivalence to the
installed files, not independently obtained vendor release hashes.

An `-ini:` argument test against the installed executable did not establish a
connection. A profile with loose INIs alone exited with code 0 without login.
The successful bootstrap used a configuration package **in the workspace
profile**, containing only `BaseVersion.ini` and `WindowsLauncher.ini`.
Original game packages were not rewritten. The profile used local account
configuration; official credentials were not copied.

Computer Use observed the build 1.0.1.1 login screen. The native client requested
`/1.0/Release/query_client_url` and `/1.0/Release/server_info` from C# and
received HTTP 200. `/1.0/Release/query_quality_device` returned 404 because its
contract was not implemented; the login screen still loaded. After the user
handled Windows dialogs, C# logs recorded account/role login, `CS_ENTER_MAP`,
`CS_FIN_ENTER_MAP`, and UDP locations. The user directly confirmed movement
on December 14, 2026; this is distinct from automated input testing.

Profile resources remained a recognized base-resource subset. Bootstrap changes
did not restore missing city resources, subtitles, or battle data. The earlier
profile launcher, its private manifest, configuration package, native logs, and
game files remain local. The newer DLL adapter source is in `client_bridge/`.

## Findings

C# testing used a staging client outside the official installation. Staging
included extra bootstrap, chat/practice, localization, resume, and diagnostic
components. Some files were hard links or junctions into the installation;
editing a linked file can change its source. The old staging environment must
not be treated as an unmodified client.

Bootstrap was observed through `CPPUtil.GetClientUrlQueryUrl` → native
`USPFunctionLibrary.GetClientUrlEndpoint` → HTTP `/query_client_url`.
`AuthRequired` reads `BaseVersion.ini`, section `ClientVersion`, key
`IsAuth`. No command-line endpoint override has been proven on this build;
the earlier tested mechanism used per-profile configuration.

## Historical copied-profile component boundaries

```mermaid
flowchart LR
    Launcher[Separate-session launcher] --> Verify[Build and manifest verification]
    Verify --> Session[Local-session bootstrap]
    Session --> Client[Unmodified official client files]
    Client --> Backend[Localhost C# backend]
    Launcher --> State[Workspace saves and logs]
```

The C# launcher stores profiles, manifests, and logs outside the installation.
It checks the build, payload list, binary hashes, two-INI package, and localhost
backend contract, then starts an identical executable copy. Saves remain in
backend SQLite. Normal mode uses the official launcher and original installation;
the local profile has no step that writes or restores installation bytes.

Before/after hashes covered installation EXE/DLL/PAK/IoStore/signature/INI
payloads. **2,002 files were unchanged**, with no additions, removals, or hash
changes. Runtime caches, logs, and configuration under `Saved` were outside the
payload scope. This proved local gameplay bootstrap; it did not prove that all
client SDK components stopped contacting external services or that normal
official login had been tested.

## Moving responsibilities

| Staging extension | Replacement target | Status |
| --- | --- | --- |
| Bootstrap | Profile configuration outside the installation. | Account/role/map logs and user-confirmed entry/movement. |
| Chat commands | C# chat/inventory handlers. | Available; `/give all` uses normal chat messages. |
| Practice battle | Native combat protocol and battle data. | Incomplete; the older `/battle` still requires an extension. |
| Resume | Consistent server-provided spawn position, transform, quests, and checkpoints. | Persistence exists; scene lifecycle with an unmodified client needs testing. |
| Localization/dialogue | Original language/subtitle resources matching the build. | Cannot be completed using guessed strings. |
| Client logger | Native/server logs and read-only research observations. | Server JSONL is available; the staging Lua logger is not the production target. |

## Known limitations

### Historical network redirection

On December 14, 2026, four old `hosts` entries mapped official gateway domains
`pd-release-asia-gatesvr01` through `04.silverpalacegame.com` to
`127.0.0.1`. These Windows settings are outside game-payload hashing.
Repairing game files does not remove them. Consequently, the client from the
official launcher connected to C#, requested resource keys, received a
notification without a key list, and closed the connection.

A separate helper restored those four entries after the user's UAC approval,
with a backup and result verification. DNS resolution for all four domains
was no longer loopback. Production bootstrap must keep connection settings
within the launched session rather than changing `hosts`, proxies, global
DNS, or game files.

### DLL adapter

The C++20 adapter was tested directly with resources at their official
installation locations and entered the prologue map. Native metadata is
centralized by build, with hash, image-range, and instruction-prefix checks.
Mount functions were initially unavailable and loading stalled; retrying from
a game callback resolved that issue on the tested build. Adapter source is in
`client_bridge/`; binaries are built locally. Gameplay mods remain separate.

### Gameplay and resources

Savepoint unlock/sync remain unsupported. The catalog lacks savepoint
instance/template tables for map and state validation. Client-provided IDs
alone are insufficient to establish a complete implementation.

The latest profile session also returned unsupported results for
`CS_REQ_CHECK_TELEPORT`, `CS_ROOKIE_GUIDE_EVENT_MODIFY_REQ`, and
`CS_ROOKIE_GUIDE_STEP_COMPLETE_REQ`. Successful entry/movement reports do not
remove those handler limitations.

Prologue battle requires encrypted attributes, including `attr_id=15` in the
researched encounter. Verified data, build-specific decryption context, some
resources/subtitles, and city content are unavailable. The C# migration
preserves explicit errors; monster statistics are not fabricated.

## Further work

1. Establish executable/library/configuration hash baselines and an archive inventory; store manifests outside the installation.
2. Verify per-session bootstrap on the same build, then test the normal path after closing local components.
3. Test login/role/map without additional gameplay/translation/practice PAKs. Separate bootstrap, protocol, and resource failures.
4. Complete savepoints, story state, temporary teams, and native battle data from actual artifacts. Test saves and scene transitions before removing resume extensions.
5. Test quests, subtitles/cutscenes, attacks, damage, bosses, and game restarts. Installation hashes must remain unchanged, and normal play must not require repair.

Current DLL testing has established login and prologue entry without staging
extensions or resource copies. Quests, subtitles, combat, bosses, and the
campaign still require separate verification.
