# Detective Talents and riding skill trees

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

The Rust backend persists both native world-skill trees, their remaining points
and all 45 node definitions across 78 authored levels. Queries and upgrades use
the installed build's native protobuf contracts. Schema 9 adds
`qy_world_skill_tree` and `qy_world_skill_node`; old profiles retain zero trained
nodes unless they actually upgrade one.

## Rules and costs

The node and level rows already included in `menus.json` were rechecked against
table patches 0, 7, 8, 10, 11 and 13. Their selected payloads last changed in
patch 7. Nonsecret verification hashes are in `world_skills_provenance.json`.
The native client's tree reader accepts the complete tree in a successful
upgrade response and broadcasts its changed-data event.

An upgrade validates the requested tree/node, next authored level, prerequisite
levels and separate unlock condition. `PrerequisiteRelation=0` or absent means
OR; value 1 means AND. No node or level is skipped. Costs include authored
`CostPoints`, `CostItems` and `CostCoin`. A coin identifier is a native money
type, not an item ID: the backend resolves its canonical item before spending.
The skill balance, item/currency costs, new level and asset audit share one
transaction. A later database failure restores them all.

Native results 6350 through 6355 distinguish an unknown node, maximum level,
unmet prerequisite, missing skill points, missing items/currency and missing
unlock condition. The change reason is the recovered
`ENM_ITEM_CHANGE_WORLD_SKILL_TREE_UPGRADE` enum, not a GM-spend substitute.
`GES_WorldSkillNodeLevel` objectives read actual saved node levels.

## Point policy and local testing

Official point-award triggers have not been recovered. The local default is
zero remaining points; the client's debug fake-network random levels and ten
starter points are not copied. Some authored riding levels cost zero points
while still requiring items, prerequisite levels and unlock conditions.

The explicit local bot command sets a remaining balance:

```text
/worldskill points 1 100
/worldskill points 2 100
```

Types 1 and 2 are the authored lockpicking and riding trees. Balances are bounded
to 0..1,000,000 as a local admin policy. Setting points does not grant materials,
train nodes, satisfy separate unlock conditions or reset already spent levels.
Use `/give <item_id> <quantity>` for the actual authored material, `/wallet` to
inspect money, and `/unlock all` only when deliberately testing admin gates.
`/give all` does not fabricate official skill-point earning.

The native request has no expected-level or action-receipt field. A later valid
request upgrades the next level; the server does not describe two separate
upgrade requests as an idempotent single click. Transport sequence validation
continues to reject replayed encrypted packets.

## Validation and limits

The full Release suite passed 1,922 assertions with the private city-save
fixture. Every authored level was upgraded with exact cost/balance checks.
Tests cover a single satisfied side of an OR prerequisite, locked horse nodes,
unknown/cross-tree identities, missing points/materials, maximum levels, bot
commands, corrupted saved identities, reopen and a deliberately injected
database failure after spending costs. These are backend checks.

Gameplay effect application, lockpicking behavior, riding movement/abilities
and UI animations remain unverified. Returning trained node levels does not
prove those effects work in the game. Official point earning remains missing;
the local command above is a testing/admin route, not official progression.

Requests log node/tree identifiers and native results. Responses log bounded
tree state; the per-account SQLite profile retains points and trained-node snapshots. Game files,
Lua, effects assets and resource keys are not distributed or modified here.
