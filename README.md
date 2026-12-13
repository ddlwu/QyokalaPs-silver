# QyokalaPs-silver

Backend private server lokal Silver Palace dalam **C# / .NET 10**, disertai source adapter koneksi **C++20 / DLL x64**. HTTP bootstrap, gate TCP/UDP terenkripsi, gameplay dan SQLite berjalan dalam satu proses. Runtime tidak memanggil Python atau executable backend lain. Source server, adapter dan metadata interoperabilitas tersedia di repository ini; file game serta mod gameplay tidak disertakan.

Build client acuan: **1.0.1.1**, SHA-256 executable `a100d60c3fd46452060778bcb6931c290382a3a83080717ee4e717eebcda0b45`. Build lain belum diverifikasi.

## Build dan menjalankan

Lingkungan build yang diuji: Windows 11 x64 dan .NET SDK **10.0.302**. Dependency dipin dan dikunci dalam `packages.lock.json`.

```powershell
git clone https://github.com/lvmqay/QyokalaPs-silver.git
cd QyokalaPs-silver
dotnet restore QyokalaPs-silver.slnx --locked-mode
dotnet build QyokalaPs-silver.slnx -c Release --no-restore
.\Start-Private-Server.cmd
```

Launcher memakai executable hasil publish bila tersedia; jika belum, menjalankan project C# dengan `dotnet run`. Perintah langsung:

```powershell
dotnet run --project src/Qyokala.Server -c Release -- --database server/state/offline.sqlite3
```

Biarkan terminal terbuka. **Ctrl+C** menutup layanan, koneksi dan database. Default:

| Layanan | Alamat |
| --- | --- |
| HTTP bootstrap | `http://127.0.0.1:31080/query_client_url` |
| Gate TCP/UDP | `127.0.0.1:30000–30060` |
| Gate yang diiklankan | `127.0.0.1:30014` |
| SQLite | `server/state/offline.sqlite3` |

Untuk executable Windows mandiri, tanpa instalasi Python maupun runtime .NET pada PC tujuan:

```powershell
dotnet publish src/Qyokala.Server -c Release -r win-x64 --self-contained true -o publish/win-x64
.\Start-Private-Server.cmd
```

Distribusikan seluruh folder publish, termasuk `data` dan library native. File executable tunggal saja tidak cukup. Launcher di root checkout memakai `publish/win-x64`.

## Cakupan dan status

- Handshake X25519, BLAKE2b KDF, AES-GCM, sequence TCP, replay window UDP, serta clock TCP/UDP mengikuti protokol build acuan.
- Account/role/map, karakter laki-laki level 1, tim, state awal, pengaturan modul/custom, quest/action/variable/tracking, inventory dan chat bot berjalan di C# dengan SQLite.
- Save Python memakai tabel dan BLOB protobuf yang sama. Salinan save lama berhasil dibuka C# dengan quest tetap pada step tersimpan; save asal tidak di-reset.
- Profil baru memulai Airship dan quest `10001` type `1` berdasarkan katalog. Profil lama tidak mendapat reset cerita.
- Pengujian C#: **500 assertion lulus**, termasuk **117 pertukaran referensi sintetis**, HTTP native dengan awalan versi, socket TCP/UDP terenkripsi, rollback dan reopen SQLite.
- Client staging berhasil login/loading, menampilkan protagonis laki-laki dan melanjutkan quest pada backend C#.

**Campaign official belum lengkap.** Integrasi DLL sudah berhasil login dan masuk map prolog tanpa patch payload official atau salinan resource 8,7 GB. Savepoint unlock/sync masih mengembalikan error unsupported. Data battle terenkripsi, spawn bos, subtitle lengkap dan sebagian resource belum tersedia. `/battle` masih kompatibilitas dengan ekstensi client staging, bukan native combat lengkap. `/give all` mengisi inventory biasa sesuai `HoldLimit`, bukan seluruh equipment/progression.

Pada **14 Desember 2026**, adapter DLL per sesi memuat **79 dari 79 arsip** langsung dari instalasi, menyelesaikan kompilasi shader, lalu menampilkan karakter dan NPC di map prolog `205001001001`, UID `1337`. Backend mencatat login serta enter/finish map dengan hasil sukses; pengguna mengonfirmasi berhasil. Pemeriksaan SHA-256 pada **147 file inti official di luar `Saved`** menunjukkan tidak ada perubahan. Subtitle masih menampilkan sebagian fallback `TransInfo`. Rincian dan batas hasilnya ada di [CLIENT-CLEAN.md](docs/CLIENT-CLEAN.md) dan [VALIDATION.md](docs/VALIDATION.md).

## Cara kerja koneksi game

Bayangkan game sebagai hotel. Launcher official membuka pintunya, DLL menjadi petugas pengarah, backend C# menjadi resepsionis, dan SQLite menjadi buku catatan tamu. Resource game adalah isi gudang hotel yang sudah tersedia di instalasi.

1. **Game tetap dibuka lewat launcher official.** Watcher adapter memeriksa build dan mengenali proses game yang dibuat launcher tersebut.
2. **DLL dimuat ke memori proses game.** Konfigurasi alamat layanan awal diarahkan ke localhost untuk sesi itu. Bootstrap C# kemudian memberikan alamat gate TCP/UDP lokal.
3. **Resource didaftarkan dari lokasi aslinya.** Manifest berisi path relatif, ukuran dan hash arsip. DLL menunggu fungsi engine yang valid, lalu memakai pengelola pak normal milik game untuk mount arsip. Tidak ada resource 8,7 GB yang disalin ke profil lain.
4. **C# melayani sesi permainan.** Backend menjawab handshake, login, data karakter, quest yang diimplementasikan dan masuk map. Perubahan state server disimpan di SQLite.

Penyebab layar biru kosong pada pengujian awal adalah resource belum ter-mount. Validasi fungsi native sempat datang terlalu awal, kemudian kode lama berhenti mencoba. Perbaikannya menjaga kondisi “belum siap” agar bisa dicoba lagi lewat callback game pada thread yang sesuai. Engine akhirnya menerima seluruh 79 arsip dan UI/map dapat dimuat.

Adapter tidak menulis patch pada EXE, DLL atau arsip official. Game tetap dapat menulis cache, konfigurasi dan log normalnya. Efek hook di memori berakhir ketika proses game ditutup. Build berbeda memerlukan validasi dan metadata yang cocok; mengganti nomor versi saja tidak cukup.

## Menjalankan client dengan paket adapter terpisah

Source lengkap adapter ada di [`client_bridge/`](client_bridge/), termasuk CMake, dependency native, tes, metadata build dan manifest resource. Adapter hanya menghubungkan client ke backend lokal dan memasang resource yang sudah terinstal. NoClip, ESP, ImGui dan mod gameplay lainnya tidak ikut dipublikasikan.

Untuk build pertama, pasang **Visual Studio dengan Desktop development with C++**, Windows SDK dan CMake. Lingkungan native yang diuji adalah Visual Studio 18 / MSVC 19.51 x64. Dari root checkout:

```powershell
.\Build-ClientBridge.cmd
```

Script menemukan CMake, membangun DLL serta connector, menjalankan tiga tes native, kemudian menyiapkan paket di `client_bridge/package/`. Manifest kecil ikut dipasang otomatis; Python tidak diperlukan untuk build atau menjalankan client. File game dan resource tidak disalin. Build gagal akan menghentikan proses sebelum langkah berikutnya. Panduan manual dan batas build ada di [README adapter](client_bridge/README.md).

Setelah paket siap:

1. Jalankan `Start-Private-Server.cmd` dan tunggu `SERVER_READY`.
2. Buka launcher official Silver Palace dengan game masih tertutup.
3. Jalankan `Start-Private-Client.cmd`, lalu masukkan folder instalasi yang berisi `SilverPalaceClient.exe`. Script memeriksa build dan backend, lalu memulai watcher.
4. Setujui UAC bila Windows memintanya, kemudian klik **Start Game** pada launcher official dalam waktu sepuluh menit.
5. Tunggu kompilasi shader selesai bila muncul, lalu pilih **Login Online** pada menu lokal. Hasil yang telah teruji adalah masuk map prolog melalui backend C#.

Folder instalasi juga dapat diberikan sebagai argumen:

```powershell
.\Start-Private-Client.cmd -GameDirectory "<install>"
```

Perintah connector langsung, dari folder paket:

```powershell
.\QyokalaConnect.exe --check "<install>\SilverPalace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe"
.\QyokalaConnect.exe --watch-official "<install>\SilverPalace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe"
```

`<install>` adalah folder yang berisi `SilverPalaceClient.exe` dan subfolder `SilverPalace`. Paket adapter memerlukan `QyokalaConnect.exe`, `QyokalaClientBridge.dll`, `Qyokala.ClientBridge.ini` dan `Qyokala.InstalledContent.tsv` dalam satu folder di luar instalasi game. `--check` hanya memeriksa identitas file dan HTTP backend; keberhasilan gameplay harus dilihat di game dan log.

Untuk kembali ke sesi biasa, tutup game dan watcher lokal sebelum membuka game dari launcher official. Save backend tetap berada di SQLite. Lokasi log adapter adalah `%LOCALAPPDATA%\QyokalaPS\ClientBridge\Logs\<pid>.jsonl`.

## Pengujian dan dokumentasi

```powershell
dotnet run --project tests/Qyokala.Server.Tests -c Release
```

Tes memakai database sementara dan port ephemeral. `reference/python` hanya arsip implementasi sebelum migrasi serta pembentuk fixture opsional. Python tidak diperlukan untuk build, tes C#, administrasi database, atau runtime server.

- [Cara menjalankan](docs/RUNNING.md)
- [Integrasi database dan backup](docs/DATABASE.md)
- [Arsitektur C#](docs/ARCHITECTURE.md)
- [Bukti dan batas validasi](docs/VALIDATION.md)

## Lisensi

Kode original yang dicakup memakai **Qyokala Community License 1.0**, lisensi custom source-available dengan identitas `LicenseRef-Qyokala-Community-1.0`. Naskah resmi ada di [LICENSE](LICENSE); penjelasan bahasa Indonesia dan contoh penerapannya ada di [panduan lisensi](docs/licensing/README.md).

- Penggunaan, modifikasi, dan distribusi nonkomersial diperbolehkan sesuai ketentuan lisensi.
- Fork yang dibagikan wajib menyertakan source lengkap. Operator layanan jaringan wajib menyediakan source lengkap versi yang benar-benar dijalankan, termasuk perubahan dan cara build, dengan lisensi yang sama.
- Donasi sukarela tanpa imbalan diperbolehkan. Donasi tidak boleh menjadi syarat akses atau ditukar dengan VIP, item, fitur, prioritas, maupun manfaat yang dijanjikan.
- Pihak lain tidak mendapat izin menjual build, akses, akun, langganan, item atau layanan hosting berbasis project, maupun memonetisasinya lewat iklan, sponsorship berbayar atau afiliasi.
- Hak komersial **pengembang asli `lvmqay (Qyokala)`** atas kode yang dimilikinya atau yang memiliki izin komersial memadai tetap dicadangkan. Pembuat fork atau kontributor tidak otomatis mendapat pengecualian tersebut; kode kontribusi pihak lain juga tidak otomatis boleh dikomersialkan oleh pengembang asli.

Lisensi ini bukan AGPL/GPL dan bukan lisensi open source yang disetujui OSI. Ringkasan ini tidak menggantikan [ketentuan lengkap](LICENSE).

Lisensi project tidak melisensikan ulang dependency, game/asetnya, atau materi yang direkonstruksi/diekstraksi dari client. `server/protocol/` dan `server/content/` dikecualikan dari pemberian izin project kecuali suatu file secara terpisah dan tegas dinyatakan dicakup. Lihat [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) untuk batas cakupan dan inventaris dependency.

Kode original adapter koneksi juga dicakup lisensi project. Metadata build hasil analisis client dan dependency native tetap mengikuti pengecualian serta notice masing-masing. Publikasi source ini mempertahankan lisensi komunitas yang telah disepakati.
