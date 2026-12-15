# Gameplay systems and manual test order

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

This continuation describes backend behavior now implemented in Rust for client build 1.0.1.1.
It does not establish official campaign parity. New behavior is checked with
temporary databases and protocol messages. Isolated native-client observations
and user gameplay confirmations are reported separately. Installed game files
are not edited.

## Implemented behavior

| System | Backend behavior | Remaining verification or limits |
| --- | --- | --- |
| Character teams | Up to 32 persisted team definitions, ownership validation, active member/team switching, separate UTF-8 name updates, attribute snapshots, return to the saved male protagonist | Switching, animations, and every character's combat need game tests; authored temporary story teams remain separate |
| Bulk grants | Character/equipment/motive/currency/costume categories, native notifications, unique IDs, repeated-grant protection | Only authored unlockable characters and supported effects are granted |
| Character growth | Existing exact level-up and breakthrough costs; admin maximum within recovered attribute profiles | Normal world breakthrough quests are not completed by an admin command |
| Talent | Native query, node prerequisites, character level/break requirements, exact item/coin costs, persisted levels and attribute contributions | Skill animations and combat effects need game tests |
| Detective / riding talents | Both native trees, 45 nodes / 78 levels, exact prerequisites, item/coin/point costs and atomic persistence | Gameplay effects and official point earning remain unverified; [world skill guide](WORLD-SKILLS.md) |
| Constellation | Six authored sequential points per supported character, one awakening item per activation, persisted point flags and attribute contributions | Client affix/skill behavior needs game tests |
| Character costume | Unlock, owner validation, selection and persistence | Client rendering remains for manual testing |
| Motive skin | Native skin query/unlock/change messages, weapon identity validation, break-skin requirements, persistence | Admin costume grants unlock eligible authored skin IDs; a break skin still requires its configured breakthrough |
| Motive progression | Amplify, matching-copy refinement, authored breakthroughs/skin, base-card decomposition and upgraded attributes across supported refinement tiers | Official refund rounding, developed-card decomposition and manual gameplay remain unverified; see [Amplify](MOTIVE-AMPLIFY.md) and [duplicates](DUPLICATES.md) |
| Savepoint / teleport | Authored activation, native point travel, persistent spawn selectors, same-map checks, reconnect and world-filtered snapshots | Physical levels outside the admitted path set and dynamic gameplay remain gated; see [fast travel](FAST-TRAVEL.md) |
| Item use | Fixed reward boxes, recipe unlocks, selected-reward boxes and stamina consumables; atomic consume/grant | Buff application, timed item batches and unknown random drops remain gated |
| Stamina | Persistent amount/recovery anchor, natural recovery, consumables, capacity validation, native player attributes and global constants | Stamina spending by unfinished dungeon systems is not implemented |
| Shop | Authored static goods/costs, bounded multi-item carts, rollback on later failure, purchase audit | Timed/limited/refresh shops, unknown prerequisites, satiety and shopping time effects remain gated |
| Feature gates | Supported level/ownership/story-event conditions, native query, read acknowledgement, explicit admin menu unlock | An unlocked menu does not implement its gameplay system |
| Activity milestones | Supported permanent level/world/quest conditions and exact configured reward claims with duplicate protection | Server activity scheduling, timed resets, and unknown event counters remain incomplete |
| Gacha engine | Weighted draws, SR/SSR/featured guarantees, currency priority, character conversion, atomic ten-pulls, action receipts, rebates, self-selection and history | Seven banners now load an explicitly local configurable profile at normal startup. Official odds and in-game animation parity remain unverified; see [GACHA.md](GACHA.md) |

`systems.json` contains selected numerical interoperability metadata, including
240 savepoints, 126 constellation definitions, talent cost rows, and 313 patrol
cluster identities. Its manifest records source hashes and is checked at
startup. The server does not execute research scripts or client Lua.

## Admin commands

Send commands to the local Qyokala Bot. They are local admin operations and
are not official rewards or evidence of completed story objectives.

```text
/give all
/give all characters
/give all weapons
/give all currency 50000
/give all costumes
/reputation max
/level max
/character max
/talent max
/constellation max
/stamina max
/unlock all
```

`/reputation max` is an explicitly local alias of `/level max`: it selects
the highest authored team/world profile, currently team level 80 and world
level 7. It drives supported player-level milestones. It does not invent a
separate city reputation ledger, finish quests, or claim activity rewards.
Use `/character max` after the world limit has been raised to reach the
highest recovered character level. `/talent max` respects the owned
character's current level, breakthrough and node prerequisites.

`/unlock all` persists authored feature/condition gates, eligible logical maps,
92 teleport points, 240 savepoints and 20 subregion records. It does not move
the player. Savepoint icons refresh on the next normal map entry/login. It
does not force unknown quests, events, monsters or banners to succeed. See
[fast travel and story-position recovery](FAST-TRAVEL.md).
It also unlocks all 28 authored cases, 221 clues and the evidence entry without
completing their deduction graphs, stories or rewards. See [cases](CASES.md).

Stamina constants recovered from `P_ServerGlobalConfig` are 240 natural
capacity, 9,999 total capacity, and 360 seconds per recovered point.
An old save has no persisted stamina amount; the explicit local migration
policy initializes zero with a new recovery anchor. Use a consumable or
`/stamina max` for testing. This is not an inferred official starter reward.
Recovery is reconciled when stamina is read/used; a partial interval is
preserved when adding stamina below natural capacity.

## Suggested manual sequence

1. Back up the current SQLite save. Start the new backend with a copy, then
   enter the existing map. Confirm the male protagonist and quest step.
2. Use `/give all characters`. Add owned characters to a second team,
   switch teams/members, rename that team, reconnect and check both teams.
3. Use `/give all weapons`. Equip and unequip a valid weapon/motive and
   check its owner, level restrictions and attributes.
4. Use `/give all costumes`. Select a character costume and compatible
   weapon skin, reconnect and check appearances.
5. Use item boxes and selected reward boxes, then stamina consumables.
   Check the consumed count, reward amount and full-cap rejection behavior.
6. Test normal talent/constellation costs before using maximum commands.
   Check the selected character's attributes and actual skill effects.
7. Walk into a savepoint's activation radius, reconnect and inspect the
   selected point. Then test native same-map and cross-subregion fast travel.
8. Test a static shop purchase and an unaffordable cart. Then inspect
   available level milestones and claim one reward twice.

Each failure should be correlated with the session JSONL: request/reply
fields, `SAVEPOINT_*`, `GACHA_*`, `PATROL_*`, and `QUEST_SERVER_ACTION_PENDING`.
No key values or account tickets are required for gameplay diagnostics.

## Database compatibility

Schema version 5 adds saved teams, savepoints, talents, constellations,
shop/activity receipts, gacha state/history/action receipts, and energy.
Versions 0–4 migrate transactionally. The earlier active backend rejects
a version-5 save, so retain its original backup and test a copy.

```powershell
cargo test --workspace --locked
.\target\release\qyokala-server.exe --data server --audit-content
```

## Inputs still missing

- Official gacha rate/weight tables, server pool mapping, duplicate
  conversion amounts, schedules and reset policy. The distributed local
  profile enables play under explicit operator rules; it does not recover
  official behavior from a client reward preview.
- Patrol cluster positions/rotations and refresh rules. The installed
  313 positive-ID rows omit both transform fields. The backend logs an
  explicit unavailable result instead of fabricating world coordinates.
- Random drop-group payloads and two missing quest rewards. The verified
  `S_DropGroupTable` payload is empty.
- Behavior for the 10 pending server action types and unrecovered case
  parameter modes, plus later quest,
  NPC/puzzle/interaction and combat systems. See [QUEST-ACTIONS.md](QUEST-ACTIONS.md).
- Rules for remaining item effects, timed batches, buffs,
  housing and other progression systems. Definition ownership does not
  establish usable effects or a complete game.

The shortest verification path is a user-run game session on the new build,
followed by inspection of its exact rejected command/action and a matching
official response or authored server rule. These inputs cannot be replaced
by unconditional-success responses.
