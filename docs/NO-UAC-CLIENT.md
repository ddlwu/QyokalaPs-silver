# Private client data without elevation

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

The experimental `--game-userdir` connector mode runs the supported installed
game with the caller's existing token. It never calls the elevation helper.
Both the packaged wrapper and shipping executable are verified against the
matching build's SHA-256 identities before startup. Their embedded manifests
request `asInvoker`.

```powershell
.\QyokalaConnect.exe --game-userdir `
  "<install>\SilverPalace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe" `
  "<writable-directory-outside-install>"
```

Start the Rust backend first. Keep the connector running; its owned job contains
the newly created packaged wrapper and validated game child. Closing the
connector ends those owned processes. Existing official processes are never
selected by this mode. The package still needs matching installed-content
metadata and locally prepared resource keys for encrypted optional content.
This mode does not copy resource archives or the official account database.

## Why a separate user directory is necessary

The SDK ignores the engine's `UserDir` argument for some files. On the tested
installation, its read/write open of `Saved/HeSDKGlobal/Data/HeSDK` failed with
Win32 error 5. The browser component also failed to write its log and lock its
installed cache. The game subsequently terminated with exit code 999 before
login.

The connection DLL now redirects a bounded set of per-user paths in that
process: the full `HeSDKGlobal` user-data root, Config, LocalCache, Logs, crash/temporary folders, numeric
`webcache_*` folders, the exact `Binaries/Win64/debug.log` file, and the observed
`SilverPalace_PCD3D_SM6.upipelinecache`/`.upipelinecache.jnl` cache files. The targets
are inside the chosen private directory. Resource paths under Content/Paks,
Saved/Paks and PersistentDownloadDir/Paks retain their installed locations.
The routing uses Win32 file-operation hooks; it does not change ACLs, system
security settings, hosts, the official executable, or resource payloads.

The SDK also writes `HeSDKGlobal/DcData.json.tmp` outside its `Data` child.
Routing only `Data` left this atomic-save operation at the protected install
path. The adapter now routes the entire bounded SDK root, including temporary
files and rename/delete destinations. Tests exercise a real temporary-file
write, atomic rename and deletion while checking that the original paths
remain untouched. It does not copy an official account database.

A fresh local launcher handoff contains local placeholder identity data and
the installed SDK location. Official account tickets are not read or copied.
The native connection hooks still select the local backend for this session.
`--no-elevation` is also available on the older connector modes; it rejects
inaccessible Saved data instead of displaying UAC.

## Observed validation and remaining limits

On December 14, 2026, normal-token PID 24868 reached the developer login menu
after mounting 695 existing archives. Follow-up PID 24220 logged into C# with
a dummy local identity, UID 1337, and entered Airship map 205001001001. The
backend acknowledged map entry and completion. The screen showed the male
protagonist and the story objective. No UAC was requested.

The next error was `1108` for an unimplemented story temporary-team request;
that is a backend gameplay issue, distinct from launching without elevation.
Complete quests, boss combat and all subtitles are not established by this
startup result. CEF subprocesses can still report access-denied operations
against their original cache path because they do not automatically load the
connection DLL; browser-dependent features require further validation.

Native tests exercise create/write/attributes/rename/delete through the real
Win32 hooks in an isolated child, path traversal and resource exclusions,
unchanged original locations, and exit-stack logging. Diagnostic events are
written under `%LOCALAPPDATA%/QyokalaPS/ClientBridge/Logs`. Captured exception
events include handled first-chance exceptions and do not by themselves mean
that the client crashed. Keys and account packets are omitted from diagnostics.

A subsequent cutscene replay produced a real crash dump at executable RVA
`0x30b88f4` with a null archive pointer. The same call path logged denied shader
journal writes. The adapter now isolates those two exact cache files, and
PID 24092 successfully created a private pipeline cache. Resolving the crash
and completing boss combat still require the ongoing live replay; correlation
with a denied write is not proof of the crash's full cause.
