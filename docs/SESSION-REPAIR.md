# Tutorial, reconnect, and story ownership recovery

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

This change targets client build 1.0.1.1, validated by the client SHA-256 in
`CLIENT_SHA256`. The current backend implementation is Rust. The connection adapter,
official executables, and installed resource archives are not changed.

## Graphic tutorials

The native `CS_REQ_READ_GUIDE.guide_id` field is a repeated uint32, whereas
rookie-guide reports use a scalar ID. The rookie handler now checks its
command allowlist before inspecting fields. A separate graphic-guide handler
implements `CS_REQ_GUIDE_INFO` and `CS_REQ_READ_GUIDE` using 110 recovered
`P_GraphicGuideTable` definitions. The build-verified numeric metadata and its
source hashes are in `graphic_guides.json` and `graphic_guides_manifest.json`.

Read state uses `qy_unlock` with kind `graphic_guide`. Each authored fixed
reward uses the existing transactional reward receipt with source
`graphic-guide:<id>`. Read state, currency, and receipts commit together;
retries cannot award the reward twice. Unknown IDs, duplicate IDs, oversized
batches, locked guides, and unavailable rewards receive a nonzero result.
Recovered AND/OR unlock conditions are checked against persisted conditions
or supported event progress, including native rookie-guide start/completion.
Other unimplemented event types remain gated. No reward or completion is
invented to satisfy an unknown condition.

## Authenticated transport resumption

The matching client function at RVA `0x494C430` reads a 20-byte ServerFinished:
a four-byte big-endian status and an opaque 16-byte token. The recovered
OnPktServerHello function at RVA `0x494CA30` sends a 17-byte ClientFinished:
mode 1 for a new session or mode 2 for resumption, followed by the token.
These RVAs document the recovered wire format; the Rust server does not access
client memory or use process offsets.

The server issues a random 128-bit token and retains only its SHA-256 lookup
key with the application session. A resumed connection must complete a fresh
X25519/AES-GCM exchange before its token is accepted. Cipher sequences and
UDP channel identity restart under newly derived keys. The existing
application, world-entry state, temporary party, and battle state are retained.
The new transport supersedes the old socket; stale cleanup cannot detach
the replacement. The session registry is shared across the local gate ports.
Tokens and channel keys are not written to diagnostics.

Disconnected sessions are retained for two minutes, with at most 128 logical
sessions. These are local resource policies, not official-server constants.
Unknown and expired tokens are rejected. The registry is in memory, so a
backend restart requires a fresh game login. Tokens remain stable within a
logical session so an interrupted handshake reply can be retried.

## Story character ownership

Quest action `1100100100` gives the character voucher `11041006`. A profile
that had already unlocked that character through an administrator grant
previously remained pending. Direct quest ownership grants now recognize an
already-owned character as satisfying that ownership effect, record a
zero-delta asset audit, and let the normal quest effect receipt advance the
story. This does not create duplicate conversion currency or repeat
first-unlock materials. Ordinary duplicate character grants keep their
existing explicit conversion gate.

The captured city-save regression advances from step `11001001` to the
next authored step `11001002`, preserving character instances, the selected
team, and recorded positions. It does not complete the task or skip the
following client-controlled scene. No save is edited manually to bypass
quest progress.

## Validation and manual check

The Release run passed 1,041 assertions with a private city-save backup,
including the full bundled suite, 117 historical exchanges with explicit
feature corrections, native repeated-ID tutorial requests, encrypted
cross-gate resumption, replacement of an active socket, rejection of unknown
and expired tokens, fresh UDP position synchronization, reward idempotency,
and recovery of the captured pending quest. The original backup remained
unchanged. A published package also reached HTTP readiness on isolated ports.

After starting the updated backend and a fresh client, test reading and
closing the Partner Team tutorial, opening it again without another reward,
and continuing the city quest. The user performs gameplay verification.
Automated socket tests and save-copy tests do not establish in-game success.
