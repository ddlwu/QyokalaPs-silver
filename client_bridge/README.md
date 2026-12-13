# Qyokala Client Bridge 0.1

## Penjelasan sederhana

Adapter ini menghubungkan game yang dibuka launcher official ke backend C# lokal.
Bayangkan game sebagai hotel: launcher membuka pintunya, DLL mengarahkan tamu ke
resepsionis lokal, dan backend C# melayani login, karakter serta masuk map.
Resource adalah isi gudang yang sudah ada; engine diberi daftar lokasi arsip
agar dapat memakainya langsung.

Alur sesi yang sudah berhasil diuji:

1. `QyokalaConnect.exe` memeriksa hash build game dan backend localhost.
2. Watcher mengenali rantai proses launcher official, wrapper, lalu game.
3. Watcher memuat DLL di proses game dan menjalankan pekerja inisialisasinya.
4. DLL mengganti konfigurasi koneksi di memori dan menunggu fungsi engine valid.
5. Engine menerima 79 arsip dari lokasi instalasi asal, tanpa salinan resource.
6. Setelah shader selesai dikompilasi, login dan map prolog dijalankan melalui C#.

DLL dipertahankan sampai proses game berakhir. Tutup game untuk mengakhiri efek
sesi. Engine tetap dapat membuat cache/config/log normalnya; payload game tidak
ditulis oleh adapter. Pemeriksaan SHA-256 pada 147 file inti di luar `Saved`
menunjukkan tidak ada perubahan. Subtitle dan beberapa handler gameplay belum
lengkap; hasil masuk map tidak berarti seluruh campaign sudah selesai.

Source adapter ini diterbitkan bersama backend pada `client_bridge/`.
Mod gameplay seperti NoClip, ESP dan ImGui tidak disertakan. Kode original
memakai [Qyokala Community License 1.0](../LICENSE); metadata client dan
dependency mengikuti pengecualian pada [notice](THIRD_PARTY_NOTICES.md).

Experimental C++20 x64 adapter for the C# backend. The 2026-12-14 installed-content
test mounted 79 existing archives without resource copies, completed shader
compilation, logged in to the local C# gate, and displayed the prologue map with
UID 1337, the player character and NPCs. Gate entry/finish responses returned
success for map 205001001001. This validates prologue map entry through the DLL;
it does not establish complete quests, subtitles, combat or city/open-world
content. Translation fallback messages are still visible in the map.

The adapter changes two native configuration functions for its process lifetime.
It does not write game payload, edit hosts/proxy/firewall, add gameplay features,
patch certificate validation or modify anti-cheat. It has no hot-unload feature;
close the game to remove its runtime hooks.

`QyokalaConnect.exe` checks the local backend, target build and access to the
game's existing Saved data. If Windows requires administrator access it requests
UAC consent. It then creates its own game process, resumes its loader, verifies
the mapped system loader, loads only the adjacent `QyokalaClientBridge.dll`,
verifies its exported worker entry in the mapped DLL, starts that worker, and
waits for the DLL's verified-ready event. Failed initialization stops that
newly created process. It does not attach to arbitrary running PIDs.

The `--attach-official` mode accepts only a unique running child with the
verified `SilverPalaceLauncherGlobal.exe` → `SilverPalaceClient.exe` → target
game process chain. It also verifies the expected install paths and executable
hashes before loading the same DLL. An attachment failure leaves that official
game session open. This mode is intended for the game started with the visible
“Start Game” button in the official launcher.

## Build and offline checks

Requirements: Windows x64, MSVC C++20, CMake 3.25 or newer. This workspace uses
CMake 4.3.1-msvc1 and Visual Studio 18. No network dependency download is required.

Cara praktis dari root checkout adalah menjalankan `Build-ClientBridge.cmd`.
Script tersebut menemukan CMake, melakukan build dan tes, lalu memasang paket.
Untuk cara manual, jalankan perintah berikut dari folder `client_bridge/`:

```powershell
cmake -S . -B build -G "Visual Studio 18 2026" -A x64
cmake --build build --config Release
ctest --test-dir build -C Release --output-on-failure
cmake --install build --config Release --prefix package
```

Install CMake menyertakan `Qyokala.InstalledContent.tsv` dari manifest build
yang sudah diuji. Isinya hanya path relatif, ukuran dan hash; DLL memverifikasi
arsip lokal sebelum melakukan mount. Runtime tidak memerlukan Python.

Pemeriksaan arsip terpisah sebelum membuka game bersifat opsional dan memakai
Python 3.11 atau lebih baru:

```powershell
python scripts/prepare_installed_content.py --install "<install>" --check-only
```

`<install>` adalah folder yang berisi `SilverPalaceClient.exe` dan subfolder
`SilverPalace`. Alat memeriksa build dan hash 79 arsip terhadap metadata
`manifests/prologue-1.0.1.1.tsv`. Tanpa `--check-only`, alat menulis manifest
kecil di `package/`.
File game dibaca saja. Jika hash berbeda, hentikan penggunaan manifest lama dan
perbarui metadata dari hasil riset build yang sebenarnya.

The CRT and MinHook are linked statically. The package contains the launcher, one
bridge DLL, a local-server INI, the archive manifest and notices. Backend C#
remains separate. Dari root checkout, jalankan `Start-Private-Server.cmd`,
buka launcher official dengan game masih tertutup, lalu jalankan
`Start-Private-Client.cmd`. Helper meminta folder instalasi, memeriksa koneksi,
dan memulai watcher. Ia tidak memulai atau menghentikan backend secara otomatis.

```powershell
.\package\QyokalaConnect.exe --describe
.\package\QyokalaConnect.exe --check "<install>\SilverPalace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe"
```

Only after the game repair/update has completed, the local backend is running,
and file compatibility checks pass:

```powershell
.\package\QyokalaConnect.exe --game "<install>\SilverPalace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe"
```

For an existing game session started through the official launcher:

```powershell
.\package\QyokalaConnect.exe --attach-official "<install>\SilverPalace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe"
```

For a launcher that is open before the game starts, run the watcher first.
Approve Windows UAC if prompted, then press “Start Game” in the official
launcher within ten minutes:

```powershell
.\package\QyokalaConnect.exe --watch-official "<install>\SilverPalace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe"
```

Untuk mengulang hasil sukses: jalankan backend C#, buka launcher official,
jalankan `--watch-official`, setujui UAC bila diminta, lalu klik **Start Game**.
Biarkan shader selesai dan pilih **Login Online** pada menu lokal.
`--watch-official` adalah jalur yang teruji; `--game` langsung masih eksperimental.

`--check` validates disk identities and local HTTP only. It does not prove the
client has materialized native functions, asset mounting works, or login/map
loading succeeds. The launcher rejects unverified loader mappings and mismatched
native prefixes instead of calling guessed addresses. A direct client launch
has so far exited before the reflection functions initialized. The same
non-elevated launch without the DLL exited with code 999 because game Saved
data was inaccessible. An elevated launch removed that access error but the
direct client still exited with code 0 before bridge readiness. The first
official launcher child test confirmed DLL loading, but the DLL worker did not
signal readiness or write diagnostics. The worker is now started explicitly
after module and export-prefix verification. The first bootstrap-only test
reached the HTTP endpoints but remained on the blue loading artwork. The
installed-content test in PID 5520 then accepted all 79 manifest archives,
completed shader compilation and displayed the prologue map. See
[docs/VALIDATION.md](docs/VALIDATION.md) for the runtime evidence summary.

## Maintenance boundaries

- `BuildProfile.h`: all build-dependent RVAs, prefixes and file identities.
- `build-profile-provenance.json`: derivation, native string ownership and limits.
- `Policy.cpp`: exact local-session configuration rules.
- `Hooks.cpp`: native hook fallback; trampoline retention on failure.
- `Reflection.cpp`: guarded Unreal reflection dispatch and string ownership.
- `Platform.cpp`: SHA-256, bounded native reads, module/range/prefix validation.
- `DllMain.cpp`: exported initialization worker, ready/failed events and module retention.
- `Connect.cpp`: target-only startup and local HTTP check.
- `InstalledContent.cpp`: validates a bounded manifest and asks the game's normal
  pak manager to mount existing installed archives from its configuration callback.
  A validated ProcessEvent hook retries readiness on the same callback thread;
  a temporary binding failure makes no mount call and can be retried.

The installed-content manifest is installed from the committed build template.
The optional Python helper validates the same metadata against the installation.
The manifest contains relative paths, archive sizes and SHA-256 hashes, and
copies no resource files. The current
manifest describes 79 existing base/prologue archives. It is installation
specific and must be regenerated after a resource update. The component retains
the engine's archive acceptance and encryption checks and registers no keys.
`CONTENT_MOUNT_ACCEPTED` records a native successful return; it does not establish
that a particular map or subtitle loaded. `CONTENT_MOUNT_REJECTED` and
`CONTENT_MOUNT_UNAVAILABLE` keep rejected/unknown paths visible in diagnostics.

The native ABI was derived from saved runtime instructions. GetIniConfig consumes
filename, section and key input strings; their identities are captured before
the original call. Reflection dispatch changes the function slot only after
checking its expected target and output capacity. Synthetic tests exercise
both native and reflection paths, but do not establish that either path works
in the live client.

Logs go to `%LOCALAPPDATA%\QyokalaPS\ClientBridge\Logs\<pid>.jsonl` and exclude
credentials, resource keys, full request bodies and official login tokens.

The current component mounts the manifest's existing base/prologue resources
through the game's normal pak manager. It registers no encryption keys. Complete
subtitle/dialog content, unsupported gameplay handlers and other encrypted
resource groups remain outside the verified result.

The client bridge is separate from the gameplay mod project. Its complete source
is included in this repository; game payload, player saves, runtime captures and
gameplay mods are excluded. Build compatibility is limited to the verified profile.
