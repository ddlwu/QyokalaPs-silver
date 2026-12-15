# Acquaintances and quest gifting

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

The Rust backend implements native affinity initialization, ordinary gifts,
fixed level-reward claims and unlocked stage/intel/voice read state. Metadata
contains **19 acquaintance characters, 27 gifts and 190 level rows** from the
latest mounted table layers. Only owned character instances appear in the
native list. Protagonists and unknown/other-role instances cannot be used as
gift recipients.

This is a partial affinity implementation, not complete official relationship
progression. Backend tests do not prove that the corresponding game UI works.

## Native commands

| Request | Behavior |
| --- | --- |
| `CS_REQ_AFFINITY_INFO` | Real owned instances, saved level/experience, gift counters, ordinary allowances and character-specific task quotas. |
| `CS_REQ_AFFINITY_GIFT` | Validate all authored gift restrictions and quantities, consume items, apply base/preference values and advance through the defined experience thresholds atomically. |
| `CS_REQ_AFFINITY_REWARD` | Grant all unclaimed authored level rewards through the real economy and save the highest claimed level in the same transaction. |
| `CS_REQ_AFFINITY_READ_STAGE` | Mark an unlocked stage read monotonically. |
| `CS_REQ_AFFINITY_READ_INTEL` | Validate the entire requested batch against unlocked intel identities before saving its deduplicated set. |
| `CS_REQ_AFFINITY_READ_VOICE` | Apply the equivalent unlocked-voice validation and persistence. |

The native instance identity is `char_uid`. Item entries use `item_id`/`count`.
No command IDs are guessed: the existing verified descriptor/command catalog
encodes and decodes the actual build's messages.

## Quest types 42 and 53

The authored tutorial `41012`, step `41012003`, pairs character `1004` with a
one-item allowance. Native `TaskGiftQuotaEntry` explicitly permits this quota
to exist before the character is owned, independently of ordinary daily
limits. Current client code includes that allowance in its pre-gift checks.

The derived local mappings are:

- **53:** prepare the authored quota once when the exact active step enters
  its matching world. Preparation writes its receipt and sends
  `SC_AFFINITY_INFO_UPDATE_NTF`, but does **not** complete the attached guide.
- **42:** wait for an actual native gift that consumed an allowance from that
  quest. Owning the character, an earlier unrelated gift or a client progress
  claim cannot satisfy this condition.

After gifting, the guide must still acknowledge completion before the quest
advances to `41012004`. Replaying the checkpoint cannot create another quota.
Both mappings remain `runtime_verified: false`; the original server enum
names and a matching official execution trace remain unavailable.

## Ordinary limits and explicit local policies

The recovered `AffinityCommConfType` symbols resolve authored limits of
**three ordinary gift items per character** and **twelve shared gift items**.
Limits count the submitted item quantities, not the number of requests.
The local reset is **00:00 UTC**. Clock rollback does not replenish a newer
stored day. This reset schedule is private-server policy, not an official
schedule claim.

Dedicated quest allowance is consumed before ordinary allowance as an explicit
local priority policy. Invite gifts are rejected because invite-session
validation is not implemented. The info snapshot advertises zero available
invites. No extra ordinary gift allowance or efficiency bonus is invented.

Each new valid gift request is a separate operation. The transport protects
packet replay; identical requests are not deduplicated forever, because the
player may intentionally give the same item again. Fixed reward claims have
their own persisted claimed-level protection.

## Remaining gates

The authored return-gift threshold is **2,000 affinity value**, with a return
drop reference. The exact award trigger and reset semantics are not recovered.
As a conservative boundary, a request reaching that threshold in accumulated
gift value is rejected **before any item, experience or quota is consumed**.
This boundary is a local guard, not a claim about official return-gift behavior.
No replacement drop distribution is invented.

Appointments, invite sessions, assistants, memoir progression, activity-event
affinity, stage-break behavior and efficiency bonuses remain incomplete.
Their presence in client metadata does not make them implemented gameplay.

## Storage and diagnostics

Schema **11** adds `qy_affinity`, `qy_affinity_day` and
`qy_affinity_task_gift`. Native progress and red-point fields are protobuf
BLOBs. Stored quota rows must match the exact authored action, task, recipient
and original count; modified rows cannot manufacture free gifts.

`AFFINITY_GIFT_COMMITTED` records recipient, item count, gained value and
ordinary/quest quota usage. `AFFINITY_OPERATION_REJECTED` includes the native
result and reason. Existing quest diagnostics retain exact action context.
Stop the backend and back up the entire account/profile state directory before upgrading; see [DATABASE.md](DATABASE.md).

## Verification

The full Release suite passed **2,098 assertions with the private saved-city
fixture**. Tests cover authored preference values, level remainders, real item
consumption, exhausted/shared limits, UTC rollover/clock rollback, ownership
isolation, locked read identities, reward capacity rollback, reopening,
corrupt quotas and the gift/guide ordering of quest `41012`.

The recording session continued on the previous stable schema-10 package.
This development change does not hot-reload its running server or DLL.
