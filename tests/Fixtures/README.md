# Reference fixture provenance

`migration.json` contains 117 synthetic protocol exchanges and deterministic
cryptographic test vectors. It contains no player capture, official credentials,
game resource keys, or real save data. C# tests consume this committed file
directly; no Python installation or legacy backend is required.

The fixture was generated from the pre-migration implementation at commit
[`78095efbc4a2e0203ea9c26eb0e63cdd697e348f`](https://github.com/lvmqay/QyokalaPs-silver/commit/78095efbc4a2e0203ea9c26eb0e63cdd697e348f).
That revision includes English command/bot messages. The fixture's SHA-256 is:

```text
2abfdd788afde88b727856635e747e90c323809e67949b38e5f260f7385e4421
```

Historical source and generator:

- [Pre-migration implementation](https://github.com/lvmqay/QyokalaPs-silver/tree/78095efbc4a2e0203ea9c26eb0e63cdd697e348f/reference/python)
- [Synthetic fixture generator](https://github.com/lvmqay/QyokalaPs-silver/blob/78095efbc4a2e0203ea9c26eb0e63cdd697e348f/scripts/development/build_parity_fixture.py)

The legacy backend, duplicate Python database CLI, and one-time export/generation
scripts were removed from the current tree after migration. They can still be
audited at that revision. The schema, contracts, content, and fixture needed by
the current C# build remain committed.

Treat this file as a fixed regression reference. Do not regenerate expected
responses from the implementation under test merely to make a failing test
pass. New protocol behavior needs independent evidence and an explicit fixture
review. To reproduce the historical fixture, use a separate checkout of the
linked revision with its documented Python dependencies; do not overwrite a
working save or the active server's files.

The current regression runner explicitly reviews the historical empty
`CS_ACTIVITY_LIST_REQ` reply against the 15 offered, build-authored entries
and the documented local availability policy. The historical fixture bytes
remain unchanged. New event/sign-in/local-Revelation tests use disposable
SQLite profiles and separately validate transactions and native messages.
