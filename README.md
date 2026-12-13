# QyokalaPs-silver

Implementasi private server lokal Silver Palace dengan application server Python dan penyimpanan SQLite. Transport, layanan world, penyimpanan karakter/tim, quest, inventory, dan chat berjalan dalam satu proses. Repository ini hanya memuat source private server.

Build client yang menjadi acuan adalah **1.0.1.1**, dengan SHA-256 executable `a100d60c3fd46452060778bcb6931c290382a3a83080717ee4e717eebcda0b45`. Kompatibilitas dengan build lain belum diverifikasi.

## Menjalankan server

Lingkungan yang diuji: Windows 11, Python 3.13, `cryptography==49.0.0`, dan `protobuf==7.37.0`. Tidak memerlukan compiler native atau layanan database terpisah.

```powershell
git clone https://github.com/lvmqay/QyokalaPs-silver.git
cd QyokalaPs-silver
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r server\requirements.txt
.\Start-Private-Server.cmd
```

Alternatif perintah langsung:

```powershell
.\.venv\Scripts\python.exe -B server\world_server.py
```

Biarkan terminal terbuka. **Ctrl+C** menutup gate, HTTP, koneksi client, dan database milik proses ini. Endpoint default:

| Layanan | Alamat |
| --- | --- |
| HTTP bootstrap | `http://127.0.0.1:31080/query_client_url` |
| Gate TCP/UDP | `127.0.0.1:30000–30060` |
| Gate yang diiklankan HTTP | `127.0.0.1:30014` |
| SQLite | `server/state/offline.sqlite3` |

Server dapat dijalankan tanpa file client. Untuk menghubungkan game, diperlukan client dengan build yang cocok dan bootstrap yang sudah diarahkan ke localhost. File client, pengubah client, mod DLL/ImGui, resource key, save pemain, dan dump tidak disertakan. Menjalankan server tidak otomatis mengonfigurasi instalasi game.

Panduan lengkap: [cara menjalankan dan troubleshooting](docs/RUNNING.md), [integrasi database dan backup](docs/DATABASE.md), serta [arsitektur](docs/ARCHITECTURE.md).

## Cakupan implementasi

- Sesi TCP dengan X25519/AES-GCM, validasi sequence, dan heartbeat UDP terautentikasi mengikuti protokol build acuan.
- Alur account login, role login, map ready, dan penyelesaian masuk map ditangani langsung oleh `WorldService`.
- Profil lokal memakai role `1337`, karakter protagonis laki-laki dari tabel build, dan tim yang tersimpan di SQLite. Ini adalah kebijakan profil lokal, bukan sistem akun multiplayer.
- Inventory, chat bot `/give all`, quest/action/variable/tracking, pengaturan fitur, dan posisi map memiliki handler serta persistensi lokal.
- Respons untuk operasi yang belum diimplementasikan mengembalikan error protokol ketika pasangan responsnya diketahui; permintaan lain dicatat sebagai `APPLICATION_INCOMPLETE`.

Implementasi ini masih parsial. Backend mandiri ini harus diuji lagi dengan client nyata sebelum dinyatakan playable. Tes protokol sintetis tidak membuktikan animasi, combat, spawn bos, cutscene, atau campaign official lengkap. Data atribut battle terenkripsi, sebagian subtitle, dan dukungan konten/map lain masih belum lengkap. `/give all` mengisi bag biasa sesuai `HoldLimit`; bukan implementasi seluruh sistem equipment/progression.

Protokol dan data interoperabilitas mengikuti format client. Data tersebut tidak merupakan klaim kepemilikan atas game atau asetnya. Dependency Python digunakan melalui paket terpisah dengan lisensinya masing-masing. Lisensi distribusi source server belum ditetapkan.

## Pengujian

```powershell
.\.venv\Scripts\python.exe -B -m unittest discover -s server -p "test_*.py"
```

Tes memakai database sementara dan port ephemeral. Tes berbasis capture pribadi dilewati jika inputnya tidak tersedia. Hasil pemeriksaan snapshot publik dicatat di [VALIDATION.md](docs/VALIDATION.md).
