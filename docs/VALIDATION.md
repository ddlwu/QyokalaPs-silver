# Bukti validasi

## C#

Windows 11 x64, .NET SDK 10.0.302. Build Release berhasil tanpa warning/error. Publish `win-x64 --self-contained true` berhasil.

Executable hasil publish juga diuji langsung pada port/database sementara: `SERVER_READY`, kemudian `SERVER_STOPPED` dengan exit code `0`. CLI C# `db status` menghasilkan `quick_check=ok`; `db backup` membuat snapshot save migrasi dan memverifikasi integritasnya. Restore solution dalam locked mode tetap konsisten setelah publish Windows.

```powershell
dotnet run --project tests/Qyokala.Server.Tests -c Release
```

Hasil: **496 assertion lulus**, termasuk **117 pertukaran request/respons sintetis** dari implementasi sebelum migrasi. Perbandingan memeriksa command dan isi protobuf secara semantik, mengabaikan timestamp runtime serta representasi field default yang ekuivalen. Fixture menggunakan data/kunci sesi sintetis, bukan capture pemain atau resource key game.

Cakupan:

- KDF BLAKE2b dan byte AES-GCM cocok dengan referensi. Tag invalid tidak mengonsumsi sequence; replay TCP ditolak.
- Envelope, varint dan port dibatasi; input terpotong serta envelope duplikat ditolak.
- Startup, karakter/tim, atribut, settings, quest/action, chat, inventory dan fitur cocok dengan referensi.
- Settings tepat 1 MiB diterima; merge yang melampaui batas ditolak dengan rollback data dan versi.
- Tim tidak dimiliki, atribut level belum diketahui, world tracking ID salah dan variable tidak dideklarasikan ditolak.
- Save schema versi nol, inventory, karakter dan quest bertahan pada reopen; backup serta integritas SQLite diperiksa.
- Client socket menjalankan X25519/ClientFinished, account/role/map, notifikasi kedatangan, heartbeat TCP dan location UDP terenkripsi pada port ephemeral.
- Replay UDP, nonce reuse, cached duplicate reply, clock server dan arah kunci diperiksa.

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

Log runtime, save pemain, dump, client dan mod tidak masuk Git. Rancangan berikutnya ada di [CLIENT-CLEAN.md](CLIENT-CLEAN.md).
