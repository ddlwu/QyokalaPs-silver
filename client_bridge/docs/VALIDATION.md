# Hasil uji 14 Desember 2026

Source adapter dibangun dengan MSVC 19.51.36252.0, konfigurasi Release x64.
Tiga pemeriksaan CTest lulus. Tes memeriksa kontrak konfigurasi, kepemilikan
string native, dan dispatch refleksi sintetis; hasil itu dipisahkan dari uji game.

Sesi game PID 5520 dibuka melalui launcher official dan watcher adapter.
DLL yang diuji memiliki SHA-256
`be4ae81fd67b391e08f8e19e8d7969db7125260113cee3d9ac041232fa25ffcf`.
Hash ini mengidentifikasi artifact sesi tersebut, bukan jaminan seluruh build
ulang akan byte-identik karena path/debug metadata build dapat berbeda.

Alur yang diamati langsung:

- Manifest 79 arsip diverifikasi terhadap file instalasi yang ada.
- Fungsi native mula-mula belum siap; percobaan ulang pada callback game lolos.
- Engine menerima 79 arsip, tanpa penolakan, melalui pengelola pak normalnya.
- Kompilasi shader selesai dan layar login tampil.
- Backend C# membalas enter/finish map `205001001001` dengan `result=0`.
- UID 1337, karakter laki-laki, NPC, tangga serta penanda quest terlihat di map.
- Pengguna mengonfirmasi “berhasil dan work”.

Tidak ada resource yang disalin untuk jalur DLL ini dan tidak ada resource key
yang didaftarkan. SHA-256 147 file inti instalasi di luar `Saved` tetap sama.
Resource patch di `Saved` memiliki inventaris berbeda dari baseline lama;
contoh patch yang diperiksa dibuat sebelum sesi ini. Tidak ada klaim seluruh
resource `Saved` mendapat perbandingan hash lengkap sebelum/sesudah.

Fallback `TransInfo` masih terlihat. Savepoint dan sejumlah handler gameplay
masih belum lengkap. Uji input gerak otomatis belum cukup untuk mengatribusikan
perubahan koordinat tertentu. Campaign lengkap, kota/open world, combat dan bos
belum tercakup dalam keberhasilan ini.

Log lokal dapat dibaca di
`%LOCALAPPDATA%\QyokalaPS\ClientBridge\Logs\5520.jsonl` dan `25868.jsonl`.
Capture server/save tidak disertakan dalam checkpoint source ini.
