# Bukti validasi

## DLL dengan resource instalasi asal — 14 Desember 2026

Pengujian sesi DLL berhasil melewati layar biru kosong dan masuk map prolog.
Game dibuka dari launcher official; adapter terpisah dimuat ke proses game.
Tidak ada resource 8,7 GB yang disalin untuk jalur ini.

- Build native Release x64 dengan MSVC berhasil; 3 pemeriksaan CTest lulus.
- Manifest memeriksa 79 arsip lokal. Log engine adapter mencatat `accepted=79,rejected=0`.
- Kondisi awal fungsi mount belum siap dapat dicoba lagi melalui callback pada thread game, tanpa memanggil alamat yang belum tervalidasi.
- Kompilasi shader mencapai selesai, layar login tampil, lalu backend C# menyelesaikan account/role/map.
- `SC_ENTER_MAP` dan `SC_FIN_ENTER_MAP` mengembalikan `result=0` untuk map `205001001001`.
- Karakter laki-laki, NPC, tangga dan penanda quest terlihat pada UID `1337`. Pengguna menyatakan “berhasil dan work”.
- Backend menerima laporan lokasi UDP. Uji tombol gerak otomatis belum cukup untuk mengatribusikan perubahan koordinat tertentu.
- SHA-256 147 file inti instalasi di luar `Saved` tetap identik. Inventaris resource `Saved` pada baseline lama sudah berbeda akibat patch yang teramati dibuat sebelum sesi uji ini; tidak ada klaim seluruh resource `Saved` dibandingkan penuh sebelum/sesudah.

Subtitle masih memuat fallback `TransInfo`; savepoint unlock/sync tetap menghasilkan
error unsupported. Hasil masuk map ini tidak membuktikan seluruh quest, combat,
bos atau konten kota/open world sudah lengkap. Runtime capture, save pemain dan
binary adapter tidak dimasukkan ke Git. Source koneksi sekarang tersedia pada
`client_bridge/`, disertai helper build dan launcher; mod gameplay tetap dikecualikan.

## Publikasi source adapter — 14 Desember 2026

Source di `client_bridge/` berasal dari checkpoint adapter lokal `5616232`.
Penyesuaian publikasi menambahkan pemasangan manifest/lisensi pada paket,
memperbarui deskripsi status CLI dan menyediakan helper build serta launcher.
Algoritma hook/mount yang dipakai pada sesi map di atas tidak diubah.

- Helper build diuji melalui Windows PowerShell, dari checkout publik tanpa memakai output build adapter lokal lama.
- CMake memilih Visual Studio 18 2026, MSVC 19.51.36252.0, Release x64; build berhasil dan ketiga CTest lulus.
- Instalasi paket menghasilkan connector, DLL, INI, manifest serta notice/lisensi. Manifest hanya metadata; tidak ada resource game dalam paket.
- `Start-Private-Client.cmd -GameDirectory "<install>" -CheckOnly` berhasil memverifikasi identitas file dan HTTP backend aktif dengan exit code `0`.
- Hash 11 file dependency native cocok dengan inventaris vendored. Daftar file commit tidak memuat binary, log, save, dump, arsip game maupun source mod gameplay.

Mode `-CheckOnly` tidak menjalankan atau memasang DLL pada game. Build paket
publik ini belum diuji sebagai sesi map baru; bukti runtime map tetap berasal
dari sesi sebelumnya yang dijelaskan di atas. Tes C# sebelumnya tetap 500
assertion; publikasi adapter ini tidak mengubah implementasi backend.

## C#

Windows 11 x64, .NET SDK 10.0.302. Build Release berhasil tanpa warning/error. Publish `win-x64 --self-contained true` berhasil.

Executable hasil publish juga diuji langsung pada port/database sementara: `SERVER_READY`, kemudian `SERVER_STOPPED` dengan exit code `0`. CLI C# `db status` menghasilkan `quick_check=ok`; `db backup` membuat snapshot save migrasi dan memverifikasi integritasnya. Restore solution dalam locked mode tetap konsisten setelah publish Windows.

```powershell
dotnet run --project tests/Qyokala.Server.Tests -c Release
```

Hasil: **500 assertion lulus**, termasuk **117 pertukaran request/respons sintetis** dari implementasi sebelum migrasi. Perbandingan memeriksa command dan isi protobuf secara semantik, mengabaikan timestamp runtime serta representasi field default yang ekuivalen. Fixture menggunakan data/kunci sesi sintetis, bukan capture pemain atau resource key game.

Cakupan:

- KDF BLAKE2b dan byte AES-GCM cocok dengan referensi. Tag invalid tidak mengonsumsi sequence; replay TCP ditolak.
- Envelope, varint dan port dibatasi; input terpotong serta envelope duplikat ditolak.
- Startup, karakter/tim, atribut, settings, quest/action, chat, inventory dan fitur cocok dengan referensi.
- Settings tepat 1 MiB diterima; merge yang melampaui batas ditolak dengan rollback data dan versi.
- Tim tidak dimiliki, atribut level belum diketahui, world tracking ID salah dan variable tidak dideklarasikan ditolak.
- Save schema versi nol, inventory, karakter dan quest bertahan pada reopen; backup serta integritas SQLite diperiksa.
- Client socket menjalankan X25519/ClientFinished, account/role/map, notifikasi kedatangan, heartbeat TCP dan location UDP terenkripsi pada port ephemeral.
- Replay UDP, nonce reuse, cached duplicate reply, clock server dan arah kunci diperiksa.
- HTTP Kestrel menerima awalan `/1.0/Release/`, mempertahankan nama field kontrak, dan mencatat method/path/status tanpa query string. Rute opsional yang belum diimplementasikan tetap mengembalikan 404.

`reference/python` hanya untuk audit/perbandingan. C# tidak menjalankannya dan fixture sudah di-commit. Satu bug lama diperbaiki saat membentuk fixture: descriptor `FriendRelationData` tidak memiliki field `is_online`.

## Client lokal sesudah migrasi

Client staging 1.0.1.1 diuji dengan backend C# dan salinan save cerita lama. Save asal tetap utuh. Yang diamati:

- Handshake TCP terenkripsi serta heartbeat TCP/UDP terautentikasi.
- Account/role/map login sampai Airship tampil.
- Protagonis laki-laki `1002` terlihat; native log menunjukkan `AttrDataNum=63`, `HP=7056000`, `MAXHP=7056000` dalam satuan protokol.
- Quest `10001` type `1` tetap pada step `1000116`, tujuan “Discuss a plan with your partner”. Tidak di-reset saat migrasi.
- Posisi save dibaca dan location UDP tersimpan. Tes input gerak sesi ini belum menghasilkan perubahan koordinat yang terbukti; event location bukan bukti gerakan baru.
- UI menunjukkan ping hijau `0ms` dan clock server tidak lagi memakai template nol.

Startup lanjutan menghasilkan **dua respons unsupported**, `result=100`, untuk `CS_SAVEPOINT_UNLOCK` dan `CS_SAVEPOINT_SYNC`; client mencatat error savepoint. Tidak ditemukan exception internal backend pada sesi yang diperiksa. Semua operasi gameplay belum dapat dinyatakan sukses.

Client tersebut masih memakai konfigurasi dan ekstensi Lua staging, termasuk localization, resume dan diagnostik. Tidak ada mod DLL dimuat dalam pengujian backend. Hasil ini **belum membuktikan client bersih**. Resource/audio/shader dan komponen SDK client masih menulis error tersendiri.

## Batas gameplay

Tes Python sebelum migrasi pernah membuktikan gerakan di DarkFactory, `/give all` menghasilkan 3485 item, serta `/battle` mengaktifkan HUD/input serangan melalui ekstensi client. Itu bukan bukti combat native C# pada client bersih. Handler inventory/chat C# diperiksa melalui fixture.

Spawn bos, damage musuh, seluruh cutscene/subtitle dan campaign sampai open world **belum terverifikasi**. Data battle terenkripsi, temporary team tertentu, savepoint dan sebagian resource belum lengkap. Handler tidak mengarang sukses, hadiah quest atau statistik musuh.

Log runtime, save pemain, dump, client dan mod tidak masuk Git. Pengujian profil terpisah berikutnya dicatat di [CLIENT-CLEAN.md](CLIENT-CLEAN.md).
