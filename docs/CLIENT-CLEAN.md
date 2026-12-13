# Client lokal dengan payload official tetap utuh

## Metode terkini: adapter DLL per sesi

Pada 14 Desember 2026, game dari launcher official berhasil login ke backend C#
dan menampilkan map prolog melalui adapter DLL terpisah. DLL mendaftarkan 79
arsip yang sudah berada di instalasi. Jalur ini tidak memakai profil salinan
resource 8,7 GB.

Urutannya adalah verifikasi build, pemuatan DLL ke child game dari launcher
official, pengalihan bootstrap ke localhost di memori, mount resource asal,
kompilasi shader, lalu login dan masuk map. Fungsi mount yang belum siap tidak
dipanggil; validasi dicoba lagi dari callback game pada thread yang sesuai.
Manifest hanya berisi path relatif, ukuran dan hash file. Engine tetap memakai
pemeriksaan arsip normalnya dan adapter tidak mendaftarkan resource key baru.

Log menunjukkan seluruh 79 arsip diterima tanpa penolakan. C# membalas enter
dan finish map `205001001001` dengan `result=0`. Karakter laki-laki, NPC, tangga
serta penanda quest terlihat pada UID `1337`; pengguna mengonfirmasi berhasil.
SHA-256 147 file inti di luar `Saved` tetap identik. Subtitle, savepoint, battle
dan konten kota belum lengkap; lihat [VALIDATION.md](VALIDATION.md).

### Mengulang pengujian

1. Jalankan backend dan tunggu `SERVER_READY`.
2. Buka launcher official dengan game masih tertutup.
3. Dari paket adapter lokal, jalankan `QyokalaConnect.exe --check <client.exe>`,
   kemudian `QyokalaConnect.exe --watch-official <client.exe>`.
4. Setujui UAC jika diminta, klik **Start Game** dalam sepuluh menit, lalu tunggu
   kompilasi shader selesai dan pilih **Login Online** pada menu lokal.

Gunakan tanda kutip untuk path yang mengandung spasi. Path executable lengkap
dan contoh perintah ada di [README](../README.md#menjalankan-client-dengan-paket-adapter-terpisah).
Source adapter tersedia pada [`client_bridge/`](../client_bridge/). Jalankan
`Build-ClientBridge.cmd` sekali untuk menyiapkan paket, lalu gunakan
`Start-Private-Client.cmd` dari root checkout. Binary hasil build, file game
dan mod gameplay tidak dimasukkan ke Git.

Log adapter berada di `%LOCALAPPDATA%\QyokalaPS\ClientBridge\Logs\<pid>.jsonl`.
Marker yang dapat diperiksa adalah `CONTENT_MANIFEST_READY`,
`OFFICIAL_BRIDGE_READY`, `CONTENT_MOUNT_FINISHED`, kemudian schema/result
login dan map pada log C#. `CONTENT_BINDINGS_WAITING` memuat detail RVA,
proteksi memori dan prefix yang diamati; alamat yang belum cocok tidak dipakai.
Kondisi binding belum siap dapat terjadi sebelum marker ready dan bukan bukti
bahwa mount sudah berhasil.

Tutup game untuk mengakhiri hook sesi; adapter tidak mendukung hot-unload.
Hentikan watcher lokal sebelum membuka sesi official biasa. Cache/config/log
normal milik game dapat tetap ditulis ke direktori runtime-nya.

## Riwayat profil salinan

Integrasi lokal memakai profil di luar instalasi official. Profil memakai salinan file mandiri, bukan hard link atau junction, serta satu paket konfigurasi tambahan berisi tepat dua INI. Tidak ada injector, DLL mod, script gameplay tambahan atau patch binary pada profil ini. **Pengguna mengonfirmasi berhasil masuk map dan bergerak; subtitle masih bermasalah.** Ini belum merupakan client tanpa konfigurasi tambahan atau campaign official lengkap.

## Pengujian profil terpisah

Salinan 398 file, total 8.704.335.091 byte, diverifikasi terhadap file sumber lokal. Pemeriksaan penuh launcher C# memverifikasi 383 hash EXE/DLL/archive dan pasangan sumbernya. Ini bukti kesamaan dengan instalasi yang terpasang, bukan hash rilis vendor yang diperoleh secara independen.

Percobaan argumen `-ini:` pada executable instalasi belum menghasilkan koneksi. Percobaan profil dengan INI loose saja keluar dengan kode 0 tanpa login. Mekanisme yang sudah menghasilkan bootstrap adalah paket konfigurasi **di profil workspace**, dengan `BaseVersion.ini` dan `WindowsLauncher.ini` saja. Paket game sumber tidak ditulis ulang. Profil memakai konfigurasi akun lokal; kredensial official tidak disalin.

Computer Use mengamati layar login build 1.0.1.1. Client native meminta `/1.0/Release/query_client_url` dan `/1.0/Release/server_info` ke C# dengan respons 200. Permintaan `/1.0/Release/query_quality_device` mendapat 404 karena kontraknya belum diimplementasikan; layar login tetap termuat. Setelah pengguna menangani dialog Windows, log C# mencatat account/role login, `CS_ENTER_MAP`, `CS_FIN_ENTER_MAP` dan location UDP. Pengguna mengonfirmasi gerakan langsung pada 14 Desember 2026; ini dibedakan dari pengujian input otomatis.

Resource profil masih subset resource dasar yang dikenali. Resource kota, subtitle dan data battle yang belum tersedia tidak dipulihkan oleh perubahan bootstrap ini. Launcher/profil salinan terdahulu, manifest privatnya, paket konfigurasi, log native dan file game tetap di workspace lokal. Source adapter DLL yang lebih baru tersedia pada `client_bridge/`.

## Temuan

Pengujian C# memakai client staging di luar instalasi official. Staging memiliki tambahan bootstrap, chat/practice, localization, resume dan diagnostik. Sebagian file adalah hard link atau junction ke instalasi; mengedit file terhubung dapat mengubah sumber. Staging lama tidak boleh dianggap client bersih.

Bootstrap teramati melalui `CPPUtil.GetClientUrlQueryUrl` → native `USPFunctionLibrary.GetClientUrlEndpoint` → HTTP `/query_client_url`. `AuthRequired` membaca `BaseVersion.ini`, bagian `ClientVersion`, key `IsAuth`. Belum ada argumen command line override endpoint yang dibuktikan bekerja pada build ini; mekanisme yang diuji memakai konfigurasi per profil.

## Batas komponen profil salinan terdahulu

```mermaid
flowchart LR
    Launcher[Launcher sesi terpisah] --> Verify[Verifikasi build dan manifest]
    Verify --> Session[Bootstrap sesi lokal]
    Session --> Client[File client official tetap utuh]
    Client --> Backend[Backend C# localhost]
    Launcher --> State[Save dan log di workspace]
```

Launcher C# menyimpan profil, manifest dan log di luar folder instalasi game. Ia memeriksa build, daftar payload, hash binary, paket dua INI serta kontrak backend localhost, lalu membuka salinan executable yang identik. Save tetap di SQLite backend. Mode normal memakai launcher official dan direktori instalasi asal; profil lokal tidak mempunyai langkah untuk menulis atau memulihkan byte instalasi.

Hash sebelum/sesudah membandingkan payload EXE/DLL/PAK/IoStore/signature/INI instalasi. **2.002 file tidak berubah**, tanpa file ditambah, dihapus atau berubah hash. Cache, log dan konfigurasi runtime di `Saved` dipisahkan dari cakupan payload. Pengujian ini membuktikan bootstrap gameplay lokal; belum membuktikan bahwa seluruh komponen SDK client berhenti menghubungi layanan eksternal atau bahwa game normal sudah diuji sampai login official.

## Memindahkan tanggung jawab

| Ekstensi staging | Target pengganti | Status |
| --- | --- | --- |
| Bootstrap | Konfigurasi profil di luar instalasi. | Account/role/map terlihat di log; pengguna mengonfirmasi masuk dan bergerak. |
| Chat command | Handler chat/inventory C#. | Tersedia; `/give all` memakai pesan chat normal. |
| Practice battle | Protokol combat dan data battle native. | Belum lengkap; `/battle` lama masih memerlukan ekstensi. |
| Resume | Born position, transform, quest dan checkpoint konsisten dari server. | Persistensi tersedia; lifecycle scene client bersih perlu diuji. |
| Localization/dialog | Resource bahasa/subtitle asli sesuai build. | Tidak dapat dilengkapi dengan string tebakan. |
| Logger client | Log native/server dan observasi read-only saat riset. | JSONL server tersedia; logger Lua staging bukan target produksi. |

## Kekurangan nyata

### Pengalihan jaringan lama

Pada 14 Desember 2026 ditemukan empat entri `hosts` lama yang memetakan domain
gate official `pd-release-asia-gatesvr01` sampai `04.silverpalacegame.com` ke
`127.0.0.1`. Ini pengaturan Windows di luar cakupan hash payload game. Repair file
game tidak menghapusnya. Akibatnya client dari launcher official terhubung ke C#,
meminta resource key, menerima notifikasi tanpa daftar key dan menutup koneksi.

Empat entri tersebut sudah dipulihkan melalui helper terpisah setelah persetujuan
UAC pengguna, dengan backup dan verifikasi hasil. Resolusi DNS keempat domain tidak
lagi loopback. Bootstrap produksi tidak boleh mengubah `hosts`, proxy, DNS global
atau file game: konfigurasi koneksi harus terbatas pada sesi yang diluncurkan.

### Adapter DLL

Adapter C++20 telah diuji langsung dengan resource dari lokasi official dan
berhasil masuk map prolog. Metadata native dipusatkan per build dengan
pemeriksaan hash, image range dan prefix instruksi. Fungsi mount yang belum
siap semula membuat loading berhenti; percobaan ulang dari callback game
menyelesaikan masalah tersebut pada build yang diuji. Source adapter
tersedia di `client_bridge/`; binary dibangun lokal. Mod gameplay tetap terpisah.

### Gameplay dan resource

Savepoint unlock/sync masih unsupported. Katalog belum memuat tabel instance/template savepoint untuk validasi map dan state. ID dari request client saja tidak cukup untuk menyatakan fitur lengkap.

Sesi profil terbaru juga menghasilkan unsupported untuk `CS_REQ_CHECK_TELEPORT`,
`CS_ROOKIE_GUIDE_EVENT_MODIFY_REQ` dan `CS_ROOKIE_GUIDE_STEP_COMPLETE_REQ`. Laporan
berhasil masuk/bergerak tidak menghapus batas handler tersebut.

Battle prolog membutuhkan atribut terenkripsi, termasuk row `attr_id=15` pada encounter yang diteliti. Data terverifikasi, konteks dekripsi build, sebagian resource/subtitle dan konten kota belum tersedia. Migrasi C# mempertahankan error eksplisit; statistik monster tidak direka.

## Pekerjaan lanjutan

1. Buat baseline hash file executable/library/config dan inventaris archive; simpan manifest di workspace tanpa mengubah instalasi.
2. Buktikan bootstrap per sesi pada build yang sama, kemudian periksa jalur normal setelah semua komponen lokal ditutup.
3. Uji login/role/map tanpa PAK gameplay/translation/practice tambahan. Pisahkan kegagalan bootstrap, protokol dan resource.
4. Lengkapi savepoint, state cerita, temporary team dan data battle native dari artifact nyata. Uji save/load serta perpindahan scene sebelum melepas ekstensi resume.
5. Uji quest, subtitle/cutscene, serangan, damage, bos dan keluar-masuk game. Hash instalasi harus tetap sama dan game normal tidak memerlukan repair.

Pengujian DLL saat ini sudah membuktikan login dan map prolog tanpa ekstensi
staging serta tanpa salinan resource. Kriteria quest, subtitle, combat, bos dan
campaign di atas tetap perlu pengujian tersendiri.
