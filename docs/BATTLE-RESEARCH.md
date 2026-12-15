# Battle interoperability status

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

Reference executable: build 1.0.1.1, SHA-256
`a100d60c3fd46452060778bcb6931c290382a3a83080717ee4e717eebcda0b45`.

The empty prologue arena has multiple independent causes. The private backend
rejected `CS_GET_BATTLE_DATA_REQ` with result 100, rejected story temporary-team
switches with result 1108, and did not handle `CS_ENTER_BATTLE` at all. The client
repeated the last request approximately every ten seconds. Successful resource
mounting does not establish that these gameplay contracts are implemented.

## Implemented server changes

Known battlefields now receive an explicit `SC_ENTER_BATTLE` response after map
entry. Each session allocates an encounter UID and random seed. Retrying the same
encounter preserves both. Invalid fields, unavailable blackboard content, and
requests before map entry are rejected explicitly. Leaving an encounter validates
its session identity. These handlers do not award items or advance quests.

Numeric gameplay diagnostics identify battle fields, requested attribute and
monster IDs, temporary-team sources, and savepoint IDs. Account packets and
unrestricted request bodies are excluded. Missing content produces an explicit
`BATTLE_DATA_UNAVAILABLE` event instead of being hidden behind a generic result
code. Verified rows produce `BATTLE_DATA_ISSUED`, with numeric IDs and payload
sizes rather than keys or unrestricted payload dumps. Story temporary teams
remain gated; normal-team restoration now reads the stored team even before
the client has queried its team list.

The backend now loads eleven independently captured native fight rows from a
build-bound, SHA-256-verified content file. `BattleDataCodec` implements the
recovered role/world/attribute context, native protobuf row mapping, AES-128 ECB,
XXTEA, and RC4 modes. `CS_GET_BATTLE_DATA_REQ` encrypts recovered rows for the
same local role/world identity advertised at account login. Unrecovered IDs
remain explicitly rejected. Issued battle-data groups retain their play identity,
support query/clear operations, and are bounded to 128 groups per connection.
The response's remaining_count reports this server's active issued-key count.

Release compilation completed without warnings or errors. Validation passed
563 assertions when six local official ciphertext fixtures were supplied.
These include 116 unchanged reference exchanges and one deliberately corrected
battle-data exchange that formerly returned unsupported result 100, real
encrypted TCP/UDP sockets, SQLite persistence, encounter retries, issued-data
bounds, and preservation of quest progress. The bundled suite passed 545
assertions. Private official-session fixtures remain outside the repository;
the bundled suite does not require them.

## Read-only official observation on December 14, 2026

An authorized official session of the matching executable was observed using
process queries and memory reads. The reader checked the executable path, file
hash, image dimensions, and absence of the private connection adapter. It did not
inject a DLL, write process memory, route traffic, control input, or change game
payloads. Raw captures remain in local analysis files outside this repository.

The native `SPBattleDataManager` contained genuine fight rows 15, 17, 42011, and
42012. Row 15 has 39 SDK-defined scalar fields; its base MAXHP is 7000, ATK 24,
and Def 200. These are table values, not a claim about final scaled HUD values.
Its canonical JSON field hash is
`48e3875a9bcc658c1b9a466fb838e0a9ba2d29ee42db3b289ef6023c5d14fc59`.

Captured native code established the role/world/attribute-specific cipher
context and protobuf-style row field mapping. Offline x64 emulation reproduced
seven context vectors and decoded all 39 captured row fields correctly. This
verifies those pure functions; it does not prove that a reply has been accepted
by the live private client. The encrypted reply encoder is integrated in the
newly compiled C# source; the user's current official session has not been
restarted or routed to that build.

Subsequent read-only capture obtained genuine encrypted rows 32001, 36007 and
36008. Local decryption using the recovered numeric role/world/attribute
context matched all 39 fields of each independently observed native decoded
row. Later observations increased the sample count to six, covering AES-128
ECB and XXTEA. C# decryption recovered each captured payload, and C# encryption
reproduced each genuine ciphertext byte for byte. Native mode-2 instructions
also recovered a synthetic local ciphertext in offline x64 emulation, with
only memory-management and compiler-cookie helpers emulated. The third mode
still lacks a genuine ciphertext comparison. None of these checks used a
private-client gameplay replay.

The official UI displayed Vita et Mors, combat subtitles in Indonesian, and the
following cutscene. The state recorder subsequently observed
`Dun_Airship_P` -> `TransitionMap` -> `SP_OW_Main`. Both reset-point and
interacting-reset-box systems reported map `211001001001`. The backend's map
allowlist does not currently include that map. Expanding the allowlist alone
would not reproduce the quest, spawn position, streaming, and temporary-team
contracts required for a correct transition.

After the introductory city sequence, both reset systems reported map
`100001001001`, which shares the `SP_OW_Main` asset with the story city. The
numeric map and its NPC distribution therefore matter independently of the
world asset name. This map is also absent from the current backend allowlist.

The recorder subsequently observed Mind Palace map `212001001001`, followed
by the city again and the `Dun_STATS_P` sequence with map IDs `207001001001`
and `207002001001`. These are observed contracts, not newly unlocked private
maps. Temporary-team resolution must follow the local map-team and quest-step
tables, including GenderSame/GenderRevert rules; raw template CharacterID alone
can select the wrong protagonist.

## Remaining live verification

Private PID 11824 requested rows 42011, 42012, 17 and 15 for play 100017601.
C# issued all four; read-only native observation recovered all four decoded
rows from SPBattleDataManager, including boss row 15. Encounter registration
also returned success for field 1000001. This validates the live encrypted-data
contract. The subsequent scene-loading crash was captured separately; these
results do not establish a visible or damageable boss.

The user subsequently confirmed that the boss appeared and that they were
fighting it in the recovered private session. Desktop input and autonomous
gameplay testing were stopped at the user's request. Boss appearance is now
user-confirmed; decreasing health, victory and the next map still need the
user's gameplay result. The active backend and game were left running.
An unanswered `CS_START_BATTLE` report remains a protocol gap, but the visible
spawn demonstrates that this missing acknowledgement did not prevent spawning
in that session. It must not be described as the established spawn cause.

The same session later reported `CS_LEAVE_BATTLE` with result 1
(`ENM_BATTLE_RESULT_TYPE_SUCCESS`), matching UID 1, field 1000001 and play
100017601. The server accepted it and the client completed action 100018600,
then continued through the grave scene to step 1000195. Boss completion is
therefore supported by both the user's report and the protocol trace. The
following map travel returned error 207; its repair is documented in
[STORY-MAP-TRAVEL.md](STORY-MAP-TRAVEL.md).

Replay the prologue on the private
client. Require visible boss spawning, decreasing enemy health, normal battle
completion, correct quest progression, subtitles, and entry into the observed
city map before describing the campaign as playable. Collection from one
official session is not proof that every game system is implemented.
