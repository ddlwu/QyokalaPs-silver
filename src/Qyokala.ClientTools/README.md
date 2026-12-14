# C# client preparation tools

This .NET 10 console project replaces both earlier preparation scripts. It
uses only the .NET base class libraries and has no Python dependency. The
gameplay server does not launch this tool; run it explicitly before a client
session when preparing or revalidating a package.

From the repository root:

```powershell
dotnet run --project src/Qyokala.ClientTools -c Release -- --help
dotnet run --project src/Qyokala.ClientTools -c Release -- installed --install "<game installation>" --check-only
dotnet run --project src/Qyokala.ClientTools -c Release -- resources --install "<game installation>" --keyring "<private catalog.json>"
```

`<game installation>` contains `SilverPalaceClient.exe` and `SilverPalace/`.
The tool verifies the installed shipping EXE and base DLL against the exact
SHA-256 values read from the adapter's `BuildProfile.h`. Unsupported builds
are rejected before preparing resources.

`installed` verifies the bundled 79-archive prologue template. Optional
`--manifest <three-column-template.tsv>` and `--output <manifest.tsv>` override
the template/output. Without `--check-only`, the default destination is
`client_bridge/package/Qyokala.InstalledContent.tsv`.

`resources` scans base, cache, and persistent-update PAK roots in that order.
Numeric filename ordering keeps update 2 before update 10. It hashes every
archive, validates the version-11 footer and required nonzero GUIDs, and
checks the operator's local AES-256 catalog fingerprints. The catalog's
`resource_aes_dynamic` array needs `guid_raw_hex`, `aes256_hex`, and
`key_sha256` for each entry. The catalog itself is not distributed.

Default output is the ignored `client_bridge/package/` directory. Override it
with `--output <package directory>`. Generated files are:

- `Qyokala.InstalledContent.tsv`: relative path, size, SHA-256, and NTFS FILETIME.
- `Qyokala.ResourceKeys.tsv`: Unreal FGuid digits and canonical Base64 key data.
- `Qyokala.ResourcePreparation.json`: nonsecret verification counts/identities.

Official installation files are opened read-only. Output inside that
installation, path traversal, duplicate rows/GUIDs, and reparse-point paths
are rejected. Validation finishes before outputs are written; each file is
published through a temporary file, with the archive manifest published last.
No game payload is copied. Counts are printed; keys and account data are not.

Close the private game before replacing its prepared package. Reprepare after
an official resource update. Full hashing is a preparation check; the bridge's
four-column startup check uses the recorded size/time and does not rehash the
entire installation on every launch. Successful preparation does not prove
login, mounting, subtitles, or gameplay.

Run the independent synthetic checks:

```powershell
dotnet run --project tests/Qyokala.ClientTools.Tests -c Release
```
