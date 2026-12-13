# Rancangan client dengan instalasi tetap utuh

Target berikutnya adalah integrasi lokal tanpa menulis ulang EXE/DLL, PAK, IoStore atau konfigurasi pada instalasi official. Menutup sesi private server harus memungkinkan game normal dijalankan kembali tanpa repair. **Ini rancangan; implementasi client bersih belum selesai.**

## Temuan

Pengujian C# memakai client staging di luar instalasi official. Staging memiliki tambahan bootstrap, chat/practice, localization, resume dan diagnostik. Sebagian file adalah hard link atau junction ke instalasi; mengedit file terhubung dapat mengubah sumber. Staging lama tidak boleh dianggap client bersih.

Bootstrap teramati melalui `CPPUtil.GetClientUrlQueryUrl` → native `USPFunctionLibrary.GetClientUrlEndpoint` → HTTP `/query_client_url`. `AuthRequired` membaca `BaseVersion.ini`, bagian `ClientVersion`, key `IsAuth`. Staging lama memakai PAK tambahan untuk konfigurasi tersebut. Belum ada argumen command line override endpoint/auth yang dibuktikan bekerja pada build ini; rancangan ini tidak mengarang flag launch.

## Batas komponen

```mermaid
flowchart LR
    Launcher[Launcher sesi terpisah] --> Verify[Verifikasi build dan manifest]
    Verify --> Session[Bootstrap sesi lokal]
    Session --> Client[File client official tetap utuh]
    Client --> Backend[Backend C# localhost]
    Launcher --> State[Save dan log di workspace]
```

Launcher menyimpan profil, manifest, log dan save di luar folder game. Ia memeriksa build serta health backend, lalu membuka executable asli dengan mekanisme override sesi yang telah diverifikasi. Mode normal memakai jalur launch normal. Menutup integrasi lokal tidak memerlukan pemulihan byte di disk.

Pilihan pertama adalah konfigurasi/argumen per proses yang memang didukung build. Riset berikutnya menelusuri sumber konfigurasi, nilai debug dan prioritas override pada native `GetClientUrlEndpoint`, lalu membuktikan hanya request sesi uji menuju localhost. Bila tidak tersedia, komponen bootstrap sementara dalam proses perlu dirancang berdasarkan fungsi nyata yang ditemukan. Belum ada offset/signature atau patch sementara yang dinyatakan siap pakai.

## Memindahkan tanggung jawab

| Ekstensi staging | Target pengganti | Status |
| --- | --- | --- |
| Bootstrap | Integrasi endpoint/auth per sesi tanpa perubahan file instalasi. | Mekanisme native belum dibuktikan. |
| Chat command | Handler chat/inventory C#. | Tersedia; `/give all` memakai pesan chat normal. |
| Practice battle | Protokol combat dan data battle native. | Belum lengkap; `/battle` lama masih memerlukan ekstensi. |
| Resume | Born position, transform, quest dan checkpoint konsisten dari server. | Persistensi tersedia; lifecycle scene client bersih perlu diuji. |
| Localization/dialog | Resource bahasa/subtitle asli sesuai build. | Tidak dapat dilengkapi dengan string tebakan. |
| Logger client | Log native/server dan observasi read-only saat riset. | JSONL server tersedia; logger Lua staging bukan target produksi. |

## Kekurangan nyata

Savepoint unlock/sync masih unsupported. Katalog belum memuat tabel instance/template savepoint untuk validasi map dan state. ID dari request client saja tidak cukup untuk menyatakan fitur lengkap.

Battle prolog membutuhkan atribut terenkripsi, termasuk row `attr_id=15` pada encounter yang diteliti. Data terverifikasi, konteks dekripsi build, sebagian resource/subtitle dan konten kota belum tersedia. Migrasi C# mempertahankan error eksplisit; statistik monster tidak direka.

## Urutan penerapan

1. Buat baseline hash file executable/library/config dan inventaris archive; simpan manifest di workspace tanpa mengubah instalasi.
2. Buktikan bootstrap per sesi pada build yang sama, kemudian periksa jalur normal setelah semua komponen lokal ditutup.
3. Uji login/role/map tanpa PAK gameplay/translation/practice tambahan. Pisahkan kegagalan bootstrap, protokol dan resource.
4. Lengkapi savepoint, state cerita, temporary team dan data battle native dari artifact nyata. Uji save/load serta perpindahan scene sebelum melepas ekstensi resume.
5. Uji quest, subtitle/cutscene, serangan, damage, bos dan keluar-masuk game. Hash instalasi harus tetap sama dan game normal tidak memerlukan repair.

Sukses tes server, handshake dan screenshot karakter berdiri tidak menggantikan kriteria tersebut. Client bersih baru dinyatakan selesai setelah jalur yang dipakai lulus tanpa ekstensi staging.
