# Economy, inventory, and quest rewards

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

The [gameplay systems continuation](GAMEPLAY-SYSTEMS.md) adds saved teams,
talents/constellations, savepoints, selection boxes, stamina, static shops,
activity milestones, sign-in rewards, weapon skins and a configurable
[gacha engine with labelled local defaults](GACHA.md).
Its [latest audit](content-coverage-affinity-20261215.json) records 2,945
grantable definitions and 540 gated definitions. Grant coverage is not
usable-effect coverage or proof of gameplay.

The [main-menu audit](MENU-AUDIT.md) adds Phase Plan and achievement rewards,
monotonic objective state, changed-progress notifications, static Store
transactions and complete authored Detective Talents node snapshots. Unknown
conditions and effects remain gated. Schema 7 retains objective state and adds
owned vehicle instances and compatible skin rewards; no new
runtime language or database service is required.

The [quest-action and collectible continuation](QUEST-ACTIONS.md) supersedes
the initial coverage figures below: 2,945 item definitions now have grant
handlers, 540 remain gated, 126 of 128 reward references have handlers, and
10 server action types remain unimplemented. Twenty-four derived action rules await
gameplay verification. The earlier counts below document the initial economy
checkpoint rather than current coverage.

The runtime implementation is Rust in `rust/server/src/game/economy.rs` and its domain modules.
It shares the existing process, authenticated protocol, transaction boundary,
and SQLite connection. It does not start Python, execute client Lua, load a
gameplay mod, or modify the official installation.

## Build-bound content

The installed client is version 1.0.1.1, resources 1.0.1.5, executable SHA-256
`a100d60c3fd46452060778bcb6931c290382a3a83080717ee4e717eebcda0b45`.
`economy.json` and `owned_attributes.json` have separate SHA-256 manifests and
are checked before listeners start. Numerical reference results were prepared
offline from matching client functions. The server consumes JSON directly;
the research scripts and original client scripts are not runtime dependencies.

| Metadata | Count |
| --- | ---: |
| Item definitions | 3,485 |
| Currency types / item aliases | 14 / 15 |
| Main / sub equipment templates | 175 / 1,280 |
| Motive templates | 72 |
| Ordinary gem definitions | 21 |
| Crafting recipe definitions | 190 |
| Quest definitions / steps / actions | 964 / 6,667 / 9,713 |
| Character attribute profiles | 2,580 |

Character profiles cover 30 templates at the 86 level/break combinations
actually declared by the client, up to level 80. Equipment profiles cover
unrefined equipment. [Motive Amplify](MOTIVE-AMPLIFY.md) extends Motive profiles
to all 87 authored level/break combinations and supported refinement tiers
(30,624 profiles). See [duplicate progression](DUPLICATES.md).
Fixed attributes and battle affixes remain client-filled. Five independent
full native-function combinations check the C# attribute merger, including
equipped characters and higher levels.

Definition counts do not establish playable campaigns or working item effects.
The current audit identifies 2,495 definitions with grant handlers and 990
gated definitions. Of 128 distinct quest reward references, 126 are present
and 118 have handlers for every component. Missing reward IDs are 92140001
and 92140002. Remaining reward effects include automatic book and character
skin operations. Random drop previews are not used as actual loot weights.

## Player commands

Open the local bot conversation and send:

```text
/help
/wallet
/inventory
/give 1 100000
/give 770002 300
/give 12031001 1
/give 71201011 1
/give all
/give all characters
/give all weapons
/give all currency
/give all currency 50000
/give all costumes
/quest list
```

`1` is the verified Coins item; `770002` maps to BindDiamond. Names and IDs
come from build metadata, not an assumed currency scheme. Grants respect
the item's holding limit. `/give all` tops up supported material stacks to
999 and each supported currency balance to 1,000,000. These are local
administrator targets, not official reward amounts. A higher existing
balance is preserved. The command creates one instance of each missing
supported equipment/motive template, unlocks supported characters, costumes,
and recipes, and reports actual owned/available counts by category.

The optional category forms grant their category and its authored unlock bonuses:

| Command | Scope in reference build 1.0.1.1 |
| --- | --- |
| `/give all characters` | All 21 characters with authored unlock items |
| `/give all weapons` | 175 main equipment, 1,280 sub equipment, and 72 motives |
| `/give all currency` | All 14 currency types, with a target balance of 1,000,000 each |
| `/give all currency 50000` | Top up those currencies to 50,000 each |
| `/give all costumes` | Both supported character costumes, authored unlock bonuses and eligible weapon skin IDs |

`weapons` is an administrator convenience group covering both native
equipment and motive inventories. It does not change their native types.
Nine other character templates have no authored character-unlock item and
are not fabricated into the playable roster. Default character appearances
do not require an extra costume voucher.

The optional currency target must contain only ASCII digits and be between
1 and 1,000,000, and is capped by each currency's authored holding limit.
Currency item aliases share one target balance. Repeating any category or
the combined command does not multiply unique instances, repeat unlock
bonuses, or lower existing quantities. Using costume unlocks does not equip
them automatically; choose an owned costume through its character's normal
UI. Selections survive reopening the database. A weapon's break skin still
requires its authored breakthrough level even after an admin unlock.

Bulk grants preserve the active team, protagonist, selected costume, map,
and story progress. All item changes, their audit records, and notification
encoding occur inside one database transaction. A failure rolls the whole
grant back. Unsupported automatic effects and automatic reward expansion
are counted as gated in the reply.

Category and combined commands are checked through real protobuf chat
requests against temporary databases. Visible inventory, character switching,
equipment compatibility, and costume rendering still require gameplay
verification; backend ownership does not prove that every asset renders.

The commands do not grant every progression system or unlock every quest.
`/quest next` remains an explicitly labelled debug skip and must not be used
as evidence that a story sequence works.

## Implemented protocol behavior

- Currency grants and costs persist in `qy_wallet`, emit absolute balances
  through `SC_MONEY_UPDATE`, and appear in the next map-login snapshot.
  Currency aliases share one balance; they are absent from the stack bag.
- Materials and ordinary gems use the stack bag. Motives and equipment use
  unique persisted IDs, their native query messages, bounded pagination,
  and native addition notifications. Equipment/motive lock state persists.
- Equip, unequip, and replacement validate ownership, slots, character level,
  and motive identity. Character ownership and outside-attribute notifications
  are synchronized. Unknown upgrade/enchantment states remain gated.
- Character level-up validates the four actual experience materials, rarity
  costs, coins, break cap, and world cap. Exact costs are spent atomically.
  Requests that overshoot the current cap are rejected without spending;
  unobserved server-side recycling rules are not guessed. Breakthrough uses
  the declared material, currency, and world requirements.
- Ordinary gems are validated through normal team updates. Each gem must be
  owned and occur once per team. Slot bounds, element conditions, and the
  cumulative 1/2/4 slot costs follow client configuration; the world budget
  is enforced. Wanted-mode gems are a separate, unfinished system.
- Crafting lists default and acquired recipes, validates selected material
  groups against the recipe, spends materials/coins, and grants the result
  in one transaction. Unsupported result effects roll back the entire craft.
- Supported fixed reward boxes and recipe items can be used. Unknown item
  effects return an explicit error and preserve the item.

## Quest rewards and save compatibility

Quest completion invokes the same grant service. Its source key is
`quest:<type>:<task>`. A unique receipt and nested SQLite savepoints prevent
duplicate rewards, including repeated packets and reconnects. A reward that
cannot be applied completely is stored as `pending` with its actual reason;
no partial currency/material grants escape the transaction. Completion and
the next authored quest still proceed.

On map entry, completed quests lacking a successful receipt are processed.
This recovers rewards missed by earlier backend versions. A pending reward
can retry after its data or capacity problem is resolved. Resetting a quest
does not erase its successful reward receipt.

Additive schema version 2 initialization retains older saves. Earlier backend
builds reject the upgraded version; use a pre-upgrade backup to downgrade.
Legacy currency stacks
migrate to a single wallet using the highest known balance across aliases,
not their sum; the former bulk grant created duplicate alias stacks.
Legacy raw equipment vouchers are not expanded into millions of instances.
They remain stored until `/give all` creates the corresponding usable
instance and removes that raw stack. Back up a save before upgrading.

`qy_asset_audit` records committed grants/costs with source, item, delta,
resulting count, and timestamp. `qy_reward_receipt` stores exact pending
reasons. JSONL includes bounded economy request IDs/counts, native replies,
and exception diagnostics; resource keys and account secrets are excluded.

## Audit and verification

Current Rust checks:

```powershell
cargo test --workspace --locked
.\target\release\qyokala-server.exe --data server --audit-content
```

The Rust audit prints to standard output. The committed reports below are historical snapshots and are not regenerated by this command. The committed
[content coverage report](content-coverage-20261214.json) lists every quest,
gated item, reward issue, and server action type. That initial checkpoint identified
34 server action types whose behavior is not implemented; only validated
client reports and authored map arrival/travel types are handled. Quest
acceptance conditions, savepoints, NPC/puzzle systems, shops, gacha, and the
full campaign still require work. This is not an official-parity claim.

Validation: 658 bundled assertions; 676 with six local ciphertext fixtures;
683 with those fixtures plus compatibility checks on a backup of the user's
city save. The source backup remains hash-identical. A self-contained server
started and stopped on separate localhost ports with `quick_check=ok`.
These new economy features have not been tested through the live game UI.
The active city session was left running for the user to control.
