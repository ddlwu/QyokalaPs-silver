# Revelation and configurable private-server rules

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

The server contains a Rust gacha engine, not a claim of recovered official
probabilities. The matching client declares seven pool IDs and display
reward lists. Installed `P_GachaTable` has a placeholder row without the
required drop IDs or rarity rate. The verified server drop-group payload
is empty. Those UI lists are not used as uniform random distributions.

Normal server startup now loads the user-authorized local profile
`server/gacha-private-defaults.json`, copied to `data` during build/publish.
It is explicitly **not an official probability or scheduling profile**.
All seven client-declared banners are configured. The defaults are:

- Base weights: SSR 1%, SR 9%, R 90%, equally divided among the authored
  items within each tier using exact integer weights. Guarantees change
  the effective distribution.
- SSR hard guarantee at 80 draws; SR-or-better guarantee at 10 draws.
- One item 21100002 per single draw; ten per ten-pull. All banners use
  that ticket under this local policy. No real-money payment is involved.
- Character duplicates convert into one authored awakening item.
- Permanent availability; no daily or total limit. Reset offset UTC+7.
- Counters are stored per pool ID; separate banner IDs do not share pity
  under this local implementation.
- Featured guarantees, rebates and self-selection are explicitly disabled
  until an operator supplies corresponding rules.

Edit `server/gacha-private-defaults.json` before starting the Rust backend.
The individual `rewards[].weight` values control the distribution; labels
and provenance text are descriptive. Rust loads this file from the selected data directory at startup; restart the backend after editing it.
The Rust CLI does not expose the former gacha override flags. Configure the loaded policy file directly; an empty `pools` array disables all pools.
Startup prints a local-rules notice and logs the configuration SHA-256.
The bot command `/gacha rules` reports configured base odds, pity and costs.
Static client banner text may still describe official rules; the operator
profile and bot output define this private server's behavior.

For local testing, `/give 21100002 100` grants 100 tickets. `/give all`
also includes supported ticket items. The server never grants test funds
merely because a banner is opened.

Without a configured profile, queries return a per-pool unavailable code
and draw/claim operations cannot spend items. Synthetic test fixtures remain
separate from the explicitly authorized distributed local profile.

## Implemented engine behavior

Full awakening stacks previously caused result 2405 after `/give all`:
the observed banner 2002 converted owned characters to items already at
999/999. Schema 12 adds `qy_gacha_overflow` for a **local overflow-reserve
policy**. Excess ordinary duplicate-conversion items are durably awarded to
this reserve instead of failing the draw, deleting inventory or inventing a
currency conversion. The bag still respects its authored cap. Reserved items
are not spendable until delivered.

A bot notice identifies newly reserved rewards. `/gacha overflow` lists them;
`/gacha claim` retries delivery. Authenticated gameplay requests also deliver
items when space opens. Native ceremony conversion lists describe the total
award, including its reserved portion; inventory notifications contain only
delivered balances. This is not an official overflow-mail implementation.
Non-stack effects and unsupported item types retain their existing validation.

Reservations, cost, pity and history commit together. Delivery subtracts
exactly what was granted and rolls back on failure. `GACHA_DRAW_REJECTED` now records pool, stage, selected reward,
result and the concrete failure reason; completed draws log remaining reserves.

The matching native protobuf labels `action_id` as an analytics identifier;
`s_CSM_G_Gacha` reads it from `TrackSystem:GetActionID("Gacha")`. The recording
reuses `1797325601000` across separate draws and multiple banners. The old
receipt shortcut incorrectly replayed the first result or rejected a different
banner/size. New authenticated draw requests now each pay and draw, even when
their analytics IDs match. Legacy `qy_gacha_receipt` rows remain unchanged for
inspection and are no longer used to suppress requests. Encrypted TCP sequence
checks reject replayed packets. There is no native application-level transaction
token, so a new request after an uncertain disconnect is not deduplicated by
its analytics ID.

- Positive integer weights and bounded SR/SSR/featured guarantees.
- Ordered payment across configured item currencies, with wallet aliases
  deduplicated so one balance cannot be spent twice.
- Single/ten-pull costs and daily/total limits, with an explicit configured
  reset timezone. UTC is not silently assumed for a missing field.
- Character unlocks, declared first-unlock extras and configured duplicate
  conversion; native precious-award messages drive client presentation.
- Atomic costs, rewards, counters, history and overflow reservations. A failure
  during a ten-pull rolls back its earlier draws and cost.
- Native `action_id` is logged as analytics only; separate requests with the
  same value perform separate paid draws. Encrypted transport rejects packet
  replay, and committed history records completed draws.
- Rebate and self-selection claims with persistent duplicate protection.
- Bounded history at `/records` (HTML) and `/records.json` (JSON), including
  the version-prefixed URL used by bootstrap. It is local profile history,
  bound to loopback, with no-cache responses.

The tests independently check interval boundaries, guarantees, duplicate
conversion, cost failure, daily reset, ten-pull rollback and retry, reopening,
and the history HTTP routes. Tests also load the distributed local profile,
verify exact rarity percentages, execute repeated paid requests for all seven
banners, and retain colliding legacy receipts without suppressing new draws.
These prove backend behavior, not official
banner parity or game animations.

## Loading an operator profile

An operator can supply a complete build-matched file without modifying the
game or rebuilding the server:

```powershell
# Edit server/gacha-private-defaults.json before starting.
.\Start-Private-Server.cmd
```

The file is limited to 1 MiB. Its root requires `client_sha256` matching
the supported executable, `scope` equal to `operator-configured`, and a
`pools` array. Every pool explicitly declares these fields:

| Field | Meaning |
| --- | --- |
| `id`, `activity` | Existing client pool ID and corresponding activity ID |
| `currencies` | Item IDs in deduction priority order |
| `single_cost`, `ten_cost` | Total cost per one/ten-pull request |
| `ssr_pity`, `sr_pity` | Maximum consecutive draws before a guaranteed eligible rarity; explicit zero disables it |
| `featured_pity` | Number of non-featured SSR results before the next SSR must be featured; explicit zero disables it |
| `start`, `end` | Unix seconds; explicit zero end means no closing time |
| `daily_limit`, `maximum_draws` | Limits; explicit zero disables the corresponding limit |
| `reset_offset_minutes` | UTC offset used to derive the configured daily boundary |
| `rewards` | Item/weight/tier/featured/duplicate rules |
| `rebates` | Draw thresholds and exact item rewards |
| `self_select_draws`, `self_select_items` | Required total and allowed selected reward IDs |
| `evidence` | Provenance of the configured rules; required and logged with successful draws |

Each reward requires `item`, positive `weight`, tier `r`, `sr`, or `ssr`,
and optional `featured`/`duplicate`. A duplicate array contains objects
with `item` and `count`. Character rewards require an explicit supported
duplicate conversion. Rewards must belong to the client's declared tier.
Each rebate object contains `draws` and a `rewards` array of item/count
objects. Zero/disabled fields must be present so an unknown field cannot
silently become a valid zero-valued rule.

Startup logs the rule file SHA-256 and configured pool count. This is a
configuration fingerprint, not proof that its contents are official.
Store private operator overrides as `*.local.json`, which Git ignores.
The distributed profile is deliberately named `gacha-private-defaults.json`
and contains a visible non-official label and provenance statement.

Persistence uses `qy_gacha_state`, `qy_gacha_draw` and `qy_gacha_overflow`.
Legacy `qy_gacha_receipt` rows are retained but unused by new native draws.
Changing active pool rules can alter the interpretation of accumulated
counters; use a separate backed-up profile when testing new rules.
