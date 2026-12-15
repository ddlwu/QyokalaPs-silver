# Duplicate rewards and Motive progression

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

This guide describes the implemented Rust domain behavior for the reference executable in the root
README. Backend tests and numerical client references are separate from
manual game verification. No official files or gameplay mods are required.

## Current duplicate paths

| Path | Implemented behavior | Limit |
| --- | --- | --- |
| Repeated banner draws | Every authenticated request draws and pays separately, even with the same analytics `action_id`. | Official probabilities, shared banner pity and schedules are not recovered. Local rules are explicit. |
| Owned character from gacha | Configured awakening-item conversion, native ceremony and full-stack reserve. | Conversion amounts and overflow reserve are private-server policy. |
| Equipment/Motive copies | Independent instance IDs, ownership, equip and lock state. | Equipment refinement/enchantment/decomposition are separate unfinished systems. |
| Motive refinement | Consume matching unlocked, unequipped normal copies; contribute their refinement tiers; retain unused cards after the cap. | No invented material-token substitute or extra fee. |
| Motive breakthrough | Exact current-tier materials, coins, world requirement, attributes and authored break skin. | Manual gameplay effects and animations remain unverified. |
| Motive decomposition | Base-level, uninvested normal cards below rarity 5; native removal and EXP-item award. | Developed cards, locked/equipped cards, souvenirs and rarity-5 cards remain protected. |
| Ordinary stacks | Authored holding limits and native absolute inventory notifications. | Full-stack reserve currently covers gacha duplicate conversion only. Other full-stack grants fail atomically. |
| Duplicate character outside gacha | Existing ownership validation preserves one owned character. | Generic duplicate conversion outside a configured gacha reward remains unavailable. |

See [gacha](GACHA.md) for the observed analytics-ID and 999/999 failures,
reserve commands and local probability rules.

## Native Motive operations

`CS_MOTIVE_REFINEUP`, `CS_MOTIVE_BREAK` and `CS_MOTIVE_DECOMPOSE` now have
dedicated handlers. They use the existing instance protobuf state in SQLite;
no new database migration beyond schema 12 is needed. Materials, consumed
instances, refunds, owner attributes and audits commit or roll back together.
Native replies, update/removal events and bounded diagnostics describe the
actual committed state.

Refinement validates the complete supplied ID list before consuming anything.
Matching copies are considered in request order, as in the bundled client
adapter. A refinement-2 source contributes two tiers. Consumption stops when
the target reaches its authored cap; later source cards remain owned. Excess
tiers in the last consumed card do not receive an invented refund. The target
may remain locked/equipped. Source cards must be unlocked and unequipped;
using the same source twice or consuming the target is rejected.

Breakthrough uses the cost row keyed by the current tier and checks the
matching current-tier world requirement. It requires that tier's maximum
level. The seventh authored breakthrough can select the matching configured
skin. Costs, skin references and destination attribute profiles must exist;
missing metadata cannot become a free upgrade.

The attribute catalog now contains **30,624 profiles**, covering all 72 Motive
templates at 87 authored level/break combinations and their supported
refinement tiers. Seventy normal templates support tiers 1–5; two souvenir
templates support tier 1 only. Values were produced offline by the matching
client functions, hash-pinned and checked against the previous base profiles.
The runtime reads numeric JSON in Rust and does not execute Lua or Python.
Client affix references are not proof of complete server combat effects.

## Decomposition settlement

Official server settlement was not captured. The current EXP denomination
conversion follows the bundled client test adapter as an explicit **local
policy**: recover configured rarity experience, use larger denominations
first, and round the final smallest denomination upward. The operation grants
exactly the native `recycle_items` returned. A full output stack rolls back
source deletion; no material is silently lost.

Developed cards are conservatively rejected with the native developed-card
error. Their partial EXP, breakthrough and refinement investment needs a
verified settlement rule before destructive decomposition can be enabled.
The older `CS_DECOMPOSE_MOTIVE`/`CS_DECOMPOSE_ITEM` family is not silently
treated as the newer Motive command; its separate item rules remain gated.

## First manual check

On a new candidate session, use one spare normal Motive copy as a refinement
material. Confirm that exactly that instance disappears, the target tier and
attributes change, and the result survives reconnect. Then test a breakthrough
at its level cap with the displayed cost, and decompose a spare untouched
low-rarity card. Use disposable cards for these destructive tests.

## Remaining game work

This increment does not complete the campaign or every menu. The maintained
[menu audit](MENU-AUDIT.md) and [quest continuation](QUEST-CONTINUATION.md)
track remaining work: ten server quest-action types, later encounter state,
property/intel progression, challenge settlement, dynamic exploration rewards,
remaining subtitles/popups and manual feature-chain verification. Unknown
metadata remains explicit; empty initialization is not counted as implemented
gameplay.
