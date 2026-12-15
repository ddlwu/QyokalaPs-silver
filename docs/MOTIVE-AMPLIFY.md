# Motive Amplify

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

The December 15 recording contains `CS_MOTIVE_LEVEUP` at 08:34:33 and
08:34:45 UTC, followed by `APPLICATION_UNSUPPORTED` and native result 100.
The screenshot shows a level 1-to-2 preview with 1,600 selected experience.
Equipping the card beforehand succeeded; the level-up command had no handler.

The Rust backend implements the native target instance, old/new level,
remaining experience and recycled-item response fields. Diagnostics record
bounded material IDs/counts and the actual result, without resource keys.

## Experience, costs and persistence

Four authored EXP items and unlocked, unequipped normal Motive instances are
accepted. Material-card experience follows the matching client reader: rarity
experience plus the configured fraction of completed-level experience. That
reader does not add partial current-level experience. Locked cards, souvenir
cards, another role's cards, duplicate identities, the target itself and
malformed saved states are rejected before any change is committed.

Destination level and coin cost use the exact rarity/level rows. Coins are
charged for levels crossed, as in the matching client preview. A rarity-5
card consumes one 1,600-EXP item and 200 Coins to reach level 2 with 800 EXP
remaining. The current breakthrough tier defines the cap; Amplify does not
grant a breakthrough or bypass its requirements.

Spending, consumed-card deletion, target growth, refunds and audits share one
SQLite transaction. A later failure restores earlier changes. Native inventory,
money, Motive update/removal and owner-attribute notifications describe the
committed result. Repeating a consumed-card request cannot consume it twice.
A new ordinary EXP-item request is a new upgrade; the command has no native
application-level request token.

Growth uses the existing `qy_motive` protobuf data. No installed game file or
resource copy is required.

## Attribute provenance and limits

`motive_progression.json` is checked against its hash manifest and executable
identity before listeners start. It includes 240 cost rows, 87 level/break
combinations, 16 constants, eight break-limit rows and 30,624 numeric attribute
profiles: all 72 templates at those combinations and their supported refinements. Profiles were
produced offline by matching client attribute functions and checked against
the existing base-level profiles. The server runs Rust and loads JSON; Python and
client Lua are not runtime dependencies or public source files.

Equipped characters now use upgraded Motive profiles. The old level-1-only
gate would otherwise break later character/equipment operations after Amplify.
The [duplicate progression continuation](DUPLICATES.md) now implements native
refinement, breakthrough and base-card decomposition. Unknown profiles and
developed-card decomposition settlement remain gated.

## Explicit local overflow rule

Official server refund rounding has not been observed. Overflow currently
follows the bundled client **test adapter**, using `ExpRecycleRate`: largest
EXP items first, floor for larger denominations and ceil for the smallest,
with the adapter's strict minimum-refund threshold. This is an explicit local
policy, not an official settlement claim. Granted items match the native
`recycle_items` list. An undeliverable refund rolls back the whole upgrade.

## First manual checks

Tests compare twelve calculations with separately executed client functions
and check every rarity/break cap, native equipped growth, protected materials,
cost failure, forced-write rollback, refunds, diagnostics and SQLite reopening.
These are backend checks, not live UI verification. The recording session
remains on its earlier backend during development.

After starting the candidate in a new session:

1. Select a level-1 rarity-5 Motive and one 1,600-EXP item, then Amplify.
2. Confirm level 2, 800 remaining EXP, one fewer item and 200 fewer Coins.
3. Check owner attributes, reopen the Motive menu and reconnect to verify
   persistence. Check material-card selection and cap/refund behavior on a
   separate test card.

UI animations and later progression still require manual verification.
