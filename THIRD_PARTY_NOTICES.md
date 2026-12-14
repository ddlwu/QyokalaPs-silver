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

## C# package inventory

The source project references NuGet packages; it does not vendor their source
or native binaries into this repository. The following license expressions
were read from the installed package metadata corresponding to the committed
lock files. This inventory does not replace the packages' full license and
notice files.

| Package | Version | Declared license |
| --- | --- | --- |
| [BouncyCastle.Cryptography](https://www.nuget.org/packages/BouncyCastle.Cryptography/2.6.2) | 2.6.2 | MIT; preserve the package's complete `LICENSE.md`, including any additional component notices. |
| [Google.Protobuf](https://www.nuget.org/packages/Google.Protobuf/3.33.5) | 3.33.5 | BSD-3-Clause |
| [Microsoft.Data.Sqlite](https://www.nuget.org/packages/Microsoft.Data.Sqlite/10.0.10) | 10.0.10 | MIT |
| [Microsoft.Data.Sqlite.Core](https://www.nuget.org/packages/Microsoft.Data.Sqlite.Core/10.0.10) | 10.0.10 | MIT |
| [SQLitePCLRaw.bundle_e_sqlite3](https://www.nuget.org/packages/SQLitePCLRaw.bundle_e_sqlite3/3.0.2) | 3.0.2 | Apache-2.0 |
| [SQLitePCLRaw.config.e_sqlite3](https://www.nuget.org/packages/SQLitePCLRaw.config.e_sqlite3/3.0.2) | 3.0.2 | Apache-2.0 |
| [SQLitePCLRaw.core](https://www.nuget.org/packages/SQLitePCLRaw.core/3.0.2) | 3.0.2 | Apache-2.0 |
| [SQLitePCLRaw.provider.e_sqlite3](https://www.nuget.org/packages/SQLitePCLRaw.provider.e_sqlite3/3.0.2) | 3.0.2 | Apache-2.0 |
| [SourceGear.sqlite3](https://www.nuget.org/packages/SourceGear.sqlite3/3.50.4.2) | 3.50.4.2 | The inspected nuspec declares no SPDX license expression. Its description identifies native builds of SQLite; see the package's own terms and upstream notices. It is not relicensed by this project. |

The Bouncy Castle package credits The Legion of the Bouncy Castle Inc. Its
notice and other applicable upstream attributions must not be replaced with
a claim that Qyokala owns those components.

## Archives and binary distributions

The pre-migration Python implementation, its dependency list, and one-time
generators are available in Git history, rather than the current source tree.
Their dependencies were not vendored and retain their own licenses; they are
not part of the C# runtime. See [fixture provenance](tests/Fixtures/README.md)
for the historical revision used to generate the committed exchanges.

A self-contained .NET publish also carries runtime and native components.
Anyone distributing such an output must retain the applicable upstream
license, copyright and notice files for the actual components distributed,
as well as the project LICENSE. This source-repository inventory alone is
not a complete notice bundle for every possible binary distribution.
