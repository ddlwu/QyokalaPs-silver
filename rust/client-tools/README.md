# Rust client preparation tools

`qyokala-client-tools` is an independent Cargo binary for read-only client
validation and preparation of local manifests/key files. It is not loaded by
the server and has no .NET or Python dependency.

From the repository root:

```powershell
cargo build --release --locked -p qyokala-client-tools
.\Prepare-ClientContent.cmd --help
.\Prepare-ClientContent.cmd installed --install "<game installation>" --check-only
.\Prepare-ClientContent.cmd resources --install "<game installation>" --keyring "<private catalog.json>"
```

The installation directory contains `SilverPalaceClient.exe` and
`SilverPalace/`. Shipping EXE/base-library identities come from the adapter's
committed `BuildProfile.h`, embedded at build time. Unsupported hashes reject
preparation before archive publication.

`installed` verifies the bundled 79-archive prologue template. Optional
`--manifest <three-column-template.tsv>` and `--output <manifest.tsv>`
override inputs/output. Check-only creates no output. Otherwise the default
output is `client_bridge/package/Qyokala.InstalledContent.tsv`.

`resources` scans base, cache and persistent-update PAK roots in that order,
using numeric filename sorting. It checks version-11 footers, exact sizes/hashes,
FILETIME metadata, GUID coverage and operator-supplied key fingerprints.
It creates a manifest, private key TSV and preparation report in the ignored
package directory. Game-resource bytes copied: **zero**.

The private catalog shape is `resource_aes_dynamic` with entries containing
`guid_raw_hex`, `aes256_hex` and `key_sha256`. The tool does not discover
or extract keys, decrypt assets, log key values or read official account tickets.
Zero/duplicate GUIDs, missing coverage, bad fingerprints, malformed footers,
output inside the installation, traversal and reparse paths are rejected.
The native FGuid word order and canonical 32-byte Base64 format are preserved.

All input validation finishes before publishing. Each output is atomically
replaced and the archive manifest is published last. Reprepare with the game
closed after resource updates; do not treat a stored timestamp as a replacement
for a new full hash verification.

Synthetic tests cover input preservation, source identity, mount ordering,
GUID/Base64/FILETIME interoperability, check-only behavior, invalid content
and rejected output paths:

```powershell
cargo test --locked -p qyokala-client-tools
```

These tests do not establish that the game mounted an archive or displayed text.
See [resource startup](../../docs/RESOURCE-KEYS.md) and
[adapter instructions](../../client_bridge/README.md).
