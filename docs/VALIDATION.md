# Validation evidence

## C# preparation tools and publication checks — December 14, 2026

The complete solution restored in locked mode and built in Release. The
public, self-contained server suite passed **813 assertions**, including the
117 historical exchanges. The optional private fixtures/save-copy checks
reported below are not needed to run those bundled tests.

Both former preparation scripts have been replaced by
`src/Qyokala.ClientTools`, a C# console project using only .NET base class
libraries. Its independent suite passed **20 synthetic assertions**. Local
read-only verification checked the 79-archive template, then hashed all
**695 installed PAKs** and validated coverage for **579 dynamic key GUIDs**.
Generated manifest and key rows matched the previously prepared package,
including ordering. No game payload was copied and the active game session
was not restarted. This verifies preparation compatibility, not decryption
of every asset or gameplay correctness.

The native Release build succeeded and all **five CTest checks passed**.
The current source tree contains no Python scripts; private key catalogs,
generated key files, saves, captures, binaries, and gameplay mods remain
outside publication. Historical results below describe earlier checkpoints.

## Collectibles and derived server quest actions — December 14, 2026

The C# Release build and self-contained publish succeeded. A complete run
with six private ciphertext fixtures and city-save-copy checks passed
**838 assertions**. The six new action mappings are derived from this build's
authored tables and explicitly remain unverified in live gameplay. Tests
cover the exact city parent/subquest IDs, preserving its first cutscene,
world/interaction conditions, costs/rollback, and duplicate effect receipts.
Books, skins, profile cosmetics, furniture, and supported creature ownership
also have native-protocol checks. See [QUEST-ACTIONS.md](QUEST-ACTIONS.md).

The user-requested restart launched the C# economy server and game without
UAC. At 19:40 WIB the native session completed map entry; logs sent prologue
reward updates of 40,000 Coins and 50 BindDiamond. The session later reported
city action 110010600, which the older build did not handle. At 20:05 WIB the
game was restarted with the new derived subquest handler. No game input was
sent by the assistant. The later build's gameplay result awaits user testing.

At 20:13 WIB the client completed map entry on the version-3 backend. Logs
recorded action 110010600 starting child quest 11000; the child subsequently
finished and the parent reached position-trigger step 11001121. No internal
exceptions or transport rejections appeared in the inspected session.
This is backend/client progression evidence; visible story accuracy remains
for the user to assess.

Later native rookie-guide reports lacked handlers. The staged version-4
patch adds durable guide/condition state and exact retry acknowledgements,
including the omitted-zero completion step. It passed the complete 838-check
run and a further 268-check economy/guide/save-copy run using a fresh backup
of the active city save. It has not interrupted or replaced that live session.

## C# economy and city-save compatibility — December 14, 2026

The Release build and self-contained Windows publish completed with zero
warnings/errors. The bundled checks cover 658 assertions; six private
ciphertext fixtures increase that to 676. Adding compatibility checks against
a backup of the user's city save passed 683 assertions. The original backup
remained hash-identical; map and quest steps were preserved in the upgraded
copy. The active game and backend were not restarted for these checks.

Coverage includes native wallets and aliases, holding limits, unique equipment
and motive IDs, pagination/locks, level-up costs, equip/unequip, gem ownership
and cost limits, crafting and rollback, exact system quest reward amounts,
pending/retried receipts, and database reopen. Five independent offline native
client-function combinations validate the C# owned-attribute merger. The 117
historical exchanges now include explicit economy corrections instead of
claiming that the earlier stack-only inventory was correct.

The published C# executable started on separate TCP/UDP port 32014 and HTTP
32080, passed its HTTP readiness check, stopped normally, and reported SQLite
`quick_check=ok`. This smoke test establishes startup, not gameplay. The
official shipping executable still hashes to
`a100d60c3fd46452060778bcb6931c290382a3a83080717ee4e717eebcda0b45`.

The [coverage report](content-coverage-20261214.json) identifies all current
gaps. New economy behavior still requires user testing through the game UI;
the campaign remains incomplete. See [ECONOMY.md](ECONOMY.md).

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
