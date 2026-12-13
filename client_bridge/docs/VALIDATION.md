# Test results — December 14, 2026

Adapter source was built with MSVC 19.51.36252.0 in Release x64 configuration.
All three CTest checks passed. They cover configuration contracts, native
string ownership, and synthetic reflection dispatch; those results are
separate from game testing.

Game session PID 5520 was started through the official launcher and adapter
watcher. The tested DLL had SHA-256
`be4ae81fd67b391e08f8e19e8d7969db7125260113cee3d9ac041232fa25ffcf`.
This hash identifies that session's artifact, not a guarantee that rebuilt
binaries will be byte-identical: build paths and debug metadata may differ.

Directly observed flow:

- A manifest of 79 archives was verified against the existing installation.
- Native functions were initially unavailable; retrying from a game callback succeeded.
- The engine accepted all 79 archives without rejection through its normal pak manager.
- Shader compilation completed and the login screen appeared.
- The C# backend returned `result=0` for map `205001001001` entry and finish.
- UID 1337, the male protagonist, NPCs, stairs, and quest markers appeared in the map.
- The user confirmed success.

This DLL flow copied no resources and registered no resource keys. SHA-256
hashes of 147 core installation files outside `Saved` remained unchanged.
Patch resources under `Saved` differed from an older inventory; inspected
examples predated this session. No complete before/after hash comparison of
all `Saved` resources is claimed.

`TransInfo` fallbacks remain visible. Savepoints and several gameplay handlers
are incomplete. Automated movement input was insufficient to attribute a
specific coordinate change. A complete campaign, city/open-world content,
combat, and bosses are outside this verified result.

Local logs are available at
`%LOCALAPPDATA%\QyokalaPS\ClientBridge\Logs\5520.jsonl` and `25868.jsonl`.
Server captures and saves are not included in this source checkpoint.
