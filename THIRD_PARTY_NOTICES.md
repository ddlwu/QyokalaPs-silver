# Third-party notices and excluded materials

The Qyokala Community License 1.0 in [LICENSE](LICENSE) applies only within its
stated scope. It does not replace third-party licenses, establish ownership of
game material, or grant additional rights in excluded material.

## Client-derived material

`server/protocol/` and `server/content/` contain material reconstructed or
extracted from the client and are excluded from the project license grant
unless a particular original file is separately and expressly identified as
covered. Their existing licenses, public-domain status, and applicable
statutory rights remain unaffected. Build hashes and provenance manifests do
not themselves establish a redistribution license.

The client executable, game archives, game assets, resource keys and mod files
are not distributed in this repository and are not licensed by this project.

The same client-derived exclusion covers adapter build metadata in
`client_bridge/include/bridge/BuildProfile.h`,
`client_bridge/build-profile-provenance.json` and `client_bridge/manifests/`.
Those files contain interoperability metadata, not game binaries or archives.

## Native client adapter

`client_bridge/` contains the original connection adapter and a vendored MinHook
source snapshot, including HDE64. Its exact files and SHA-256 hashes are listed
in `client_bridge/third_party/manifest.json`; no release version was inferred.
Original notices and terms are preserved in
`client_bridge/third_party/minhook/LICENSE.txt` and installed with the package.
See [the adapter notices](client_bridge/THIRD_PARTY_NOTICES.md). Gameplay mods,
including NoClip, ESP and ImGui menus, are not included.

## Rust dependency inventory

The workspace uses Cargo. Exact versions are pinned in `Cargo.lock`. The following direct runtime/test dependency license expressions were read from the resolved Windows Cargo metadata; this table does not replace upstream license and notice files.

| Crate | Resolved version | Declared license |
| --- | --- | --- |
| aes | 0.8.4 | MIT OR Apache-2.0 |
| aes-gcm | 0.10.3 | Apache-2.0 OR MIT |
| anyhow | 1.0.105 | MIT OR Apache-2.0 |
| argon2 | 0.5.3 | MIT OR Apache-2.0 |
| blake2 | 0.10.6 | MIT OR Apache-2.0 |
| getrandom | 0.3.4 | MIT OR Apache-2.0 |
| hex | 0.4.3 | MIT OR Apache-2.0 |
| http-body-util | 0.1.5 | MIT |
| hyper | 1.13.1 | MIT |
| hyper-util | 0.1.22 | MIT |
| mlua | 0.11.6 | MIT |
| prost | 0.14.6 | Apache-2.0 |
| prost-types | 0.14.6 | Apache-2.0 |
| rusqlite | 0.32.1 | MIT |
| serde | 1.0.230 | MIT OR Apache-2.0 |
| serde_json | 1.0.157 | MIT OR Apache-2.0 |
| sha2 | 0.10.9 | MIT OR Apache-2.0 |
| subtle | 2.6.1 | BSD-3-Clause |
| tempfile | 3.27.0 | MIT OR Apache-2.0 |
| tokio | 1.54.2 | MIT |
| tracing | 0.1.45 | MIT |
| tracing-subscriber | 0.3.24 | MIT |
| x25519-dalek | 2.0.1 | BSD-3-Clause |
| zeroize | 1.9.2 | Apache-2.0 OR MIT |

Transitive dependencies retain their own terms. Bundled SQLite and vendored Lua test support also retain upstream notices. Use `cargo metadata --locked --format-version 1` and the resolved crate sources when preparing a binary notice bundle. No dependency is relicensed under the project license.

## Historical implementations and distributions

The former C# and Python implementations are available only in Git history. Their packages and notices apply to those historical versions, not the current Rust build requirements. Fixed reference fixtures remain committed; see [fixture provenance](tests/Fixtures/README.md).

Distributions must retain notices for the actual native/runtime components they include. This source inventory alone is not a complete binary notice bundle. Game files, resource keys, saves and gameplay mods are excluded.
