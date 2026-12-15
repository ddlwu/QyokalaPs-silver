# Rust parity and remaining evidence

The target is the existing backend's recovered behavior, including its
unavailable branches. A native response name, empty read contract, successful
codec roundtrip or passing backend test is not proof of an implemented official
mechanic or a playable campaign.

## Implemented in Rust

| Area | Implementation |
| --- | --- |
| HTTP/accounts | Direct Hyper HTTP/1.1, bootstrap, announcements, account/profile API, one-action browser UI, isolated authenticated gacha history |
| Native transport | X25519/BLAKE2b/AES-GCM, TCP ordering, heartbeat clock, authenticated UDP, replay protection, resumable generations, cleanup |
| Economy | Transactional stack/currency aliases, fixed drops, consumables, recipes/crafting, rewards/receipts, equipment/Motive instances, cosmetics, furniture and creature ownership |
| Gacha | Configurable local probabilities/costs/pity, schedule/limits, duplicate conversion, durable overflow, rebates, self-selection, persistent draw history |
| Character/Motive progression | Character levels/breakthrough, Motive Amplify/refinement/breakthrough/decomposition, slot swaps/locks/skins, talent/constellation and combined attributes |
| Combat | Native encounter identity/UID/seed, encrypted attribute groups, verified temporary story profiles, result validation and cleanup |
| Quest lifecycle | Accept/activate/reset, reports, monotonic progress, local variables, tracking, bounded pump, rewards, successors and interrupted-encounter checkpoint recovery |
| Quest actions | All 24 configured operations in quest_action_rules.json, plus client reports and admitted map-arrival types 4/46; missing semantics remain pending |
| Travel | Map admission/physical level checks, savepoint/teleport permissions, staged spawn, persisted intents, immutable parallel-world entry/return and stale-position rejection |
| Menus | City Events, sign-in/task activities, Agenda/Abyss read preview, static currency Store/NPC shops, Phase Plan, achievements, Detective Talents |
| Cases/letters | Native clue/evidence ownership, deductions/board stages, publication/backtracking/rewards/video validation; quest-triggered letters/read/reply/costs/reward claims |
| Other state | Affinity/gifts/quotas, world time/weather, saved/temporary teams, vehicles, graphic/rookie guides, collectibles/profile settings, region/exposure queries |
| Social/admin | Per-account bot/history/read states, max/grant/unlock/debug quest commands, explicit local practice signal |
| Compatibility reads | Existing starter read/pair contracts, language and friend settings; an empty contract is not a completed mechanic |

At the migration checkpoint, all 157 predecessor literal request names that occur outside the diagnostic-only
`CS_PROGRESS_EVENT_TRIGGER` marker now have corresponding Rust paths.
This is a static source inventory, not an assertion of equal behavior for
every input. Additional template contracts are loaded from `server/contracts.json`.
The validation document identifies independent fixtures and selected behavior
checks that were actually executed.

## Unavailable or not established

- Quest types absent from configured rules and special lifecycle/travel paths
  retain pending reasons: types 9, 10, 23, 27, 28, 33, 43, 51, 52 and 54,
  covering 332 authored actions in this snapshot. Run `--audit-content` for
  the current list and counts, or read [the captured report](RUST-CONTENT-AUDIT.json).
  Several rules are derived local mappings, explicitly marked
  `runtime_verified: false` in the source metadata.
- Legacy case/evidence references absent from this build, unrecovered condition
  modes and missing graph stages cannot be reconstructed by renaming a handler.
- Combat registration/attribute exchange does not recover authoritative damage,
  loot tables or official encounter settlement. No invented successful reward
  or forced quest completion is added.
- Abyss is a metadata/menu preview, without fabricated stars, battle settlement
  or rewards. Housing placement, patrol spawn rules/coordinates absent from
  metadata, fiat purchases, timed stock and unknown item effects stay gated.
- Existing empty starter contracts (for example monthly-card/lock-picking state)
  retain their limited scope. Follow-reward claims now return unavailable
  rather than acknowledging a reward without granting one.
- The native login extension is source/Lua tested, not deployed in-game.
  Native WebView authentication handoff and both tutorial choices need client tests.
- Existing single-profile saves need an explicit backed-up import workflow.
  The primary server launcher now uses Rust. Historical tests did not switch existing sessions.
- Other client builds and equivalent-workload performance gains are unverified.

The Rust binary does not depend on the C# runtime. The predecessor source is retained only in [Git history](https://github.com/qyokala-dev/QyokalaPs-silver/tree/f20ab4f) as a reference while unresolved semantics and client integration are verified.
`gameplay_ready: false` stays in place until actual client evidence supports
changing it. No official game files are modified by the backend migration.

## Main-menu scope

| Screenshot tile | Rust scope |
| --- | --- |
| City Events | Local availability, sign-in and supported task-activity rewards |
| Agenda | Abyss metadata/layers and legacy dungeon reads; challenge mechanics remain unavailable |
| Characters | Ownership, growth, equipment, Motives, costumes, talent and constellation state |
| Partners | Saved/active team membership, names and team selection |
| City Affairs | Existing empty intel-center initialization; no invented income/progression |
| Inventory | Native stacks/currencies/instances, supported use/drop/crafting and locks |
| Commissions | Quest lifecycle/actions/tracking, with explicit unresolved types |
| Phase Plan | Authored targets/stages, local stage policy, durable progress and claims |
| Store | Authored static game-currency purchases and native tab/list responses |
| Revelation | Local configurable draws, pity/costs/duplicates/rebates/selection/history |
| Map | Admitted travel, teleport/savepoints, region ownership, parallel return and exposure queries |
| Acquaintances | Owned-character affinity, supported gifts/quotas and read/reward state |
| Detective Talents | Native tree/node data, prerequisites and transactional upgrades |
| Property | Existing empty house initialization and furniture inventory; placement/income unavailable |
| Argent Port | Existing native shop-302 routing and supported static exchanges |
| Evidence Board | Authored cases/clues/evidence, deductions, stages and supported claims |
| Sparrow Mail | Authored quest-letter delivery, read/reply, item costs and reward claims |

These are backend scopes, not claims that all menu animations or client-side
mechanics have been verified. Native menu mappings come from the existing
[build-specific audit](MENU-AUDIT.md); Rust behavior evidence is listed in
[validation](RUST-VALIDATION.md).
