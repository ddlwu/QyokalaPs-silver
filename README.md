# QyokalaPs-silver

Backend private server lokal Silver Palace dalam **C# / .NET 10**. HTTP bootstrap, gate TCP/UDP terenkripsi, gameplay dan SQLite berjalan dalam satu proses. Runtime tidak memanggil Python atau executable backend lain. Repository hanya berisi source server dan metadata interoperabilitas; file game dan mod tidak disertakan.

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
- Pengujian C#: **496 assertion lulus**, termasuk **117 pertukaran referensi sintetis**, socket TCP/UDP terenkripsi, rollback dan reopen SQLite.
- Client staging berhasil login/loading, menampilkan protagonis laki-laki dan melanjutkan quest pada backend C#.

**Belum merupakan campaign official lengkap atau client bersih.** Savepoint unlock/sync masih mengembalikan error unsupported. Data battle terenkripsi, spawn bos, subtitle lengkap dan sebagian resource belum tersedia. `/battle` masih kompatibilitas dengan ekstensi client staging, bukan native combat lengkap. `/give all` mengisi inventory biasa sesuai `HoldLimit`, bukan seluruh equipment/progression.

Rancangan integrasi yang mempertahankan instalasi game utuh ada di [CLIENT-CLEAN.md](docs/CLIENT-CLEAN.md). Migrasi bahasa backend sendiri tidak menghilangkan kebutuhan bootstrap lokal atau melengkapi konten yang belum tersedia.

## Pengujian dan dokumentasi

```powershell
dotnet run --project tests/Qyokala.Server.Tests -c Release
```

Tes memakai database sementara dan port ephemeral. `reference/python` hanya arsip implementasi sebelum migrasi serta pembentuk fixture opsional. Python tidak diperlukan untuk build, tes C#, administrasi database, atau runtime server.

- [Cara menjalankan](docs/RUNNING.md)
- [Integrasi database dan backup](docs/DATABASE.md)
- [Arsitektur C#](docs/ARCHITECTURE.md)
- [Bukti dan batas validasi](docs/VALIDATION.md)

Data protokol mengikuti format client dan tidak menjadi klaim kepemilikan game/aset. Dependency memiliki lisensinya masing-masing. Lisensi distribusi source project belum ditetapkan.
