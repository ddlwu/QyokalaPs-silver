# Installed resource keys and startup order

> Subsystem behavior/provenance note. Current implementation and commands are Rust; see [RUNNING.md](RUNNING.md) and [RUST-PARITY.md](RUST-PARITY.md). Historical source identifiers and assertion totals below describe the predecessor and are not new Rust gameplay evidence.

The 2026-12-14 runtime test in PID 692 registered 579 dynamic keys through the
build-validated `UPakMountExt::RegisterPakKey` implementation and accepted all
695 installed PAKs. The client connected to the local C# backend, received
successful role login and map entry/finish responses, and displayed UID 1337.
The loading description and the prologue's Synopsis text displayed normal
Indonesian text. Complete quest progression, every subtitle/cutscene, combat,
and savepoint operations are not established by this result.

Keys are supplied privately by the operator. No actual resource keys are
embedded in the DLL source or committed to this repository. The default zero
GUID key remains engine-owned; the adapter registers only nonzero GUIDs.

After building the client bridge, prepare a local package:

```powershell
.\Prepare-ClientContent.cmd resources --install "<game installation>" --keyring "<local verified key catalog>"
```

The Rust preparer verifies the executable build, hashes existing PAKs, checks GUID
coverage and key fingerprints, and writes local files under the ignored
`client_bridge/package/` directory. It does not copy game resources. The key
file contains Unreal FGuid digits and canonical Base64 encodings of 32-byte
keys, as expected by this build's native registration function.

The private catalog contains `resource_aes_dynamic` entries with
`guid_raw_hex`, `aes256_hex`, and `key_sha256`. The tool rejects zero GUIDs,
duplicates, incorrect key sizes/fingerprints, unsupported PAK versions,
missing GUID coverage, path traversal, and reparse-point paths. It logs counts
only. No key values or official account tickets are printed. See the
[Rust tool documentation](../rust/client-tools/README.md).

Four-column archive rows contain relative path, size, SHA-256, and exact NTFS
last-write FILETIME. During startup the DLL checks size and that timestamp
against the prior external full-hash preparation. This is a metadata cache of
the earlier hash verification, not a new full hash on every launch. Three-column
legacy manifests still trigger full runtime hashing. Reprepare after resource
updates. Rebuilding preserves an existing prepared manifest.

Preparation must finish before the first configuration callbacks: language and
UI tables can cache missing-resource results if archives are mounted afterward.
The failed PID 12020 experiment routed configuration before hashing the full
content set; its mounts completed after early UI initialization and the client
remained on the blue artwork. The corrected order prepares resource metadata
first, then registers keys and mounts archives on the verified game callback
thread. PID 692 completed mounting before the bootstrap endpoint request and
proceeded through shader compilation into the prologue.

Relevant diagnostics are `CONTENT_MANIFEST_READY`, `RESOURCE_KEYS_READY`,
`CONTENT_MOUNT_FINISHED`, and the backend's application response records. Key
values are omitted from logs. A successful native mount alone is not proof of
gameplay; the visible text and backend map responses are separate evidence.

The test used a separate SQLite save named `subtitle-native-20261214.sqlite3`.
Savepoint unlock/sync still returned result 100 and remain unfinished. The
adapter does not write official game payloads, hosts, proxies, or firewall rules.
