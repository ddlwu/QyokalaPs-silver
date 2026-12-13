# Validasi snapshot publik

Diperiksa pada 13 Desember 2026 dengan Windows 11 dan Python 3.13. Dependency yang benar-benar tersedia saat pengujian: cryptography 49.0.0 dan protobuf 7.37.0.

| Pemeriksaan | Hasil |
| --- | --- |
| Test suite Python | 64 tes, lulus; 4 dilewati karena capture lokal tidak didistribusikan. |
| World service langsung | Urutan login/map, gender protagonis, instance karakter dan tim konsisten dengan profil build. |
| Persistensi tim | Nama tim dan instance karakter bertahan setelah database ditutup dan dibuka kembali. |
| Validasi tim | Instance yang tidak dimiliki ditolak tanpa mengubah snapshot tersimpan. |
| Operasi belum didukung | Upgrade yang belum tersedia mengembalikan error protokol. |
| Integrasi TCP | Handshake fresh terenkripsi, login, map entry, teams, `/give all`, dan heartbeat melewati socket lokal. |
| CLI startup/shutdown | HTTP dan gate pada port uji terpisah merespons; proses keluar dengan kode 0 setelah timed stop. |
| Cleanup CLI | Marker proses terhapus setelah shutdown. |
| SQLite init/backup | Schema terbentuk, backup API berhasil, database backup terbuka kembali. |
| Integritas SQLite | `PRAGMA quick_check` mengembalikan `ok`. |
| Client game nyata dengan backend mandiri | Belum diuji; tidak diklaim playable atau campaign-complete. |

Tes transport dan fitur menggunakan data sementara serta koneksi lokal. Integrasi protokol sintetis tidak membuktikan visual map, combat, spawn, cutscene, subtitle atau kelengkapan konten official. Hasil pengujian client dari implementasi sebelumnya tidak digunakan sebagai bukti runtime backend mandiri ini.

Source publik tidak memuat database pemain, log sesi, token akun, resource key, executable client, dump, mod, atau output build. Metadata protobuf/katalog yang dibutuhkan runtime disertakan bersama manifest hash-nya.
