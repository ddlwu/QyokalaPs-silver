# Revelation and configurable private-server rules

The server contains a C# gacha engine, not a claim of recovered official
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

Edit this JSON before startup or provide another file with `--gacha-rules`.
The individual `rewards[].weight` values control the distribution; labels
and provenance text are descriptive. Editing the source copy requires a
rebuild/publish; editing a published `data` copy requires a backend restart.
`--no-gacha` disables all pools; it cannot be combined with `--gacha-rules`.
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

- Positive integer weights and bounded SR/SSR/featured guarantees.
- Ordered payment across configured item currencies, with wallet aliases
  deduplicated so one balance cannot be spent twice.
- Single/ten-pull costs and daily/total limits, with an explicit configured
  reset timezone. UTC is not silently assumed for a missing field.
- Character unlocks, declared first-unlock extras and configured duplicate
  conversion; native precious-award messages drive client presentation.
- Atomic costs, rewards, counters, history and action receipts. A failure
  during a ten-pull rolls back its earlier draws and cost.
- A nonzero `action_id` is a persistent idempotency key. Repeating it
  replays its receipt without new wallet or asset updates. A zero action ID
  has no application-level retry identity; encrypted transport still rejects
  replayed packets. This behavior must be checked against real client IDs.
- Rebate and self-selection claims with persistent duplicate protection.
- Bounded history at `/records` (HTML) and `/records.json` (JSON), including
  the version-prefixed URL used by bootstrap. It is local profile history,
  bound to loopback, with no-cache responses.

The tests independently check interval boundaries, guarantees, duplicate
conversion, cost failure, daily reset, ten-pull rollback and retry, reopening,
and the history HTTP routes. Tests also load the distributed local profile,
verify exact rarity percentages, execute all seven ten-pull paths and retry
each persistent action receipt. These prove backend behavior, not official
banner parity or game animations.

## Loading an operator profile

An operator can supply a complete build-matched file without modifying the
game or rebuilding the server:

```powershell
dotnet run --project src/Qyokala.Server -c Release -- --gacha-rules "D:\ServerConfig\gacha.local.json"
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

Persistence uses `qy_gacha_state`, `qy_gacha_draw`, and `qy_gacha_receipt`.
Changing active pool rules can alter the interpretation of accumulated
counters; use a separate backed-up profile when testing new rules.
