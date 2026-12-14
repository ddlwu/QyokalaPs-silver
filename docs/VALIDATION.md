# Validation evidence

## DLL using original installation resources — December 14, 2026

The DLL session progressed beyond the empty blue screen and entered the
prologue map. The official launcher started the game, and a separate adapter
loaded into its process. This flow copied no 8.7 GB resource profile.

- The native Release x64 build succeeded with MSVC; all three CTest checks passed.
- The manifest verified 79 local archives. Adapter logs recorded `accepted=79,rejected=0`.
- Initially unavailable mount bindings were retried from a callback on the game thread, without calling unvalidated addresses.
- Shader compilation completed, the login screen appeared, and C# handled account/role/map flows.
- `SC_ENTER_MAP` and `SC_FIN_ENTER_MAP` returned `result=0` for map `205001001001`.
- The male protagonist, NPCs, stairs, and quest markers appeared with UID `1337`. The user confirmed success.
- The backend received UDP location reports. Automated movement input was insufficient to attribute a specific coordinate change.
- SHA-256 hashes of 147 core installation files outside `Saved` remained identical. The older `Saved` baseline already differed because observed patches predated this session; no complete before/after hash comparison of all `Saved` resources is claimed.

Subtitles still contain `TransInfo` fallbacks; savepoint unlock/sync still
return unsupported errors. Map entry does not establish complete quests,
combat, bosses, or city/open-world content. Runtime captures, player saves, and
adapter binaries are not committed. Connection source is in `client_bridge/`
with build and launcher helpers; gameplay mods remain excluded.

## Adapter source publication — December 14, 2026

Source in `client_bridge/` came from local adapter checkpoint `5616232`.
Publication changes installed the manifest/license into the package, updated
CLI status descriptions, and added build/launcher helpers. Hook/mount
algorithms used by the map session above were unchanged.

- The build helper was tested through Windows PowerShell from the public checkout, without using the older local adapter's build output.
- CMake selected Visual Studio 18 2026 and MSVC 19.51.36252.0, Release x64; the build and all three CTests passed.
- Package installation produced the connector, DLL, INI, manifest, notices, and licenses. The manifest contains metadata only; no game resources are packaged.
- `Start-Private-Client.cmd -GameDirectory "<install>" -CheckOnly` verified file identities and the active HTTP backend, exiting with code `0`.
- Hashes of 11 native dependency files matched the vendor inventory. The commit included no binaries, logs, saves, dumps, game archives, or gameplay-mod source.

`-CheckOnly` does not launch a game or load a DLL into it. This public package
build was not tested in a new map session; map evidence remains from the earlier
session above. The previous C# result remains 500 assertions; publishing the
adapter did not change the backend implementation.

## C#

Windows 11 x64, .NET SDK 10.0.302. The Release build completed without warnings
or errors. Publishing `win-x64 --self-contained true` succeeded.

The published executable was also tested on temporary ports and a temporary
database: `SERVER_READY`, followed by `SERVER_STOPPED` with exit code `0`.
The C# `db status` CLI returned `quick_check=ok`; `db backup` created a
migration-save snapshot and verified its integrity. Locked-mode solution
restore remained consistent after Windows publishing.

```powershell
dotnet run --project tests/Qyokala.Server.Tests -c Release
```

Result: **500 assertions passed**, including **117 synthetic request/response
exchanges** from the pre-migration implementation. Comparisons check command
IDs and protobuf content semantically, ignoring runtime timestamps and
equivalent default-field representations. Fixtures use synthetic data/session
keys, not player captures or game resource keys.

Coverage:

- BLAKE2b KDF and AES-GCM bytes match the reference. Invalid tags do not consume sequences; TCP replay is rejected.
- Envelopes, varints, and ports are bounded; truncated input and duplicate envelopes are rejected.
- Startup, characters/teams, attributes, settings, quests/actions, chat, inventory, and features match the reference.
- Exactly 1 MiB of settings is accepted; merges exceeding the limit are rejected with value/version rollback.
- Unowned teams, unknown level attributes, incorrect world-tracking IDs, and undeclared variables are rejected.
- Version-zero saves, inventory, characters, and quests survive database reopening; backups and SQLite integrity are checked.
- Socket clients perform X25519/ClientFinished, account/role/map flows, arrival notifications, TCP heartbeats, and encrypted UDP locations over ephemeral ports.
- UDP replay, nonce reuse, cached duplicate replies, server clocks, and key direction are checked.
- Kestrel HTTP accepts the `/1.0/Release/` prefix, preserves contract field names, and logs method/path/status without query strings. Unimplemented optional routes still return 404.

The pre-migration implementation and its one-time generators have been removed
from the current source tree. The committed fixture remains unchanged and runs
without Python; its historical source and SHA-256 are documented in
[fixture provenance](../tests/Fixtures/README.md). One older bug was fixed when
generating it: the `FriendRelationData` descriptor has no `is_online` field.

After removing the legacy Python backend and one-time migration tools, a new
isolated output directory passed locked-mode restore, a Release build with no
warnings/errors, and all 500 C# assertions. The committed fixture hash remained
unchanged. The retained optional archive-verification helper independently
verified all 79 installed archives with zero resource bytes copied.

## Local client after migration

Staging client 1.0.1.1 was tested against C# with a copy of an older story save.
The original save remained intact. Observations:

- Encrypted TCP handshake and authenticated TCP/UDP heartbeats.
- Account/role/map login until the Airship appeared.
- Male protagonist `1002` was visible; native logs showed `AttrDataNum=63`, `HP=7056000`, and `MAXHP=7056000` in protocol units.
- Quest `10001`, type `1`, remained at step `1000116`, objective “Discuss a plan with your partner”. Migration did not reset it.
- Saved positions were read and UDP locations persisted. This session's movement-input test did not establish a coordinate change; location events do not prove new movement.
- The UI showed green `0ms` ping, and the server clock no longer used the zero-valued template.

Further startup generated **two unsupported responses**, `result=100`, for
`CS_SAVEPOINT_UNLOCK` and `CS_SAVEPOINT_SYNC`; the client logged savepoint
errors. No internal backend exception was found in the inspected session.
These observations do not establish success for every gameplay operation.

That client still used staging configuration and Lua extensions, including
localization, resume, and diagnostics. No mod DLL was loaded in this backend
test. The result **does not establish an unmodified client**. Resource/audio/
shader components and the client SDK continued to report separate errors.

## Gameplay limitations

Pre-migration Python tests previously established movement in DarkFactory,
3,485 items from `/give all`, and attack HUD/input activation through a client
extension using `/battle`. Those results do not establish native C# combat on an
unmodified client. C# inventory/chat handlers are checked through fixtures.

Boss spawning, enemy damage, all cutscenes/subtitles, and the campaign through
the open world **remain unverified**. Encrypted battle data, some temporary
teams, savepoints, and some resources are incomplete. Handlers do not fabricate
success, quest rewards, or monster statistics.

Runtime logs, player saves, dumps, game clients, and mods are excluded from Git.
Subsequent separate-profile testing is documented in
[CLIENT-CLEAN.md](CLIENT-CLEAN.md).
