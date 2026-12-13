# Arsitektur C#

Satu proses .NET 10 menjalankan Kestrel untuk bootstrap HTTP dan `TcpListener`/`UdpClient` untuk SilverNet. Runtime tidak memakai subprocess Python, adapter ke backend lain, atau library mod game.

```mermaid
flowchart LR
    Client[Client 1.0.1.1] -->|HTTP| HTTP[Kestrel bootstrap]
    Client -->|TCP / UDP terenkripsi| Gate[Gate + GateSession]
    Gate --> Schema[Catalog protobuf]
    Gate --> App[GameApplication]
    App --> Features[Quest / startup / social / position / team]
    Features --> Store[ProfileStore]
    App --> Store
    Store --> DB[(SQLite)]
```

| Source di `src/Qyokala.Server` | Tanggung jawab |
| --- | --- |
| `Program.cs`, `ServerOptions.cs` | CLI, lifecycle, validasi opsi dan shutdown. |
| `HttpBootstrap.cs` | Kontrak HTTP dengan casing JSON yang diharapkan client. |
| `Transport/Session.cs` | X25519, BLAKE2b, AES-GCM, sequence, heartbeat dan replay UDP. |
| `Transport/Gate.cs` | Listener, deadline, batas koneksi, routing dan JSONL. |
| `Protocol/Catalog.cs`, `Wire.cs`, `Message.cs` | Hash/schema build, codec protobuf dan envelope berbatas. |
| `Gameplay/GameApplication.cs` | State machine login/map, karakter/tim dan dispatcher transaksi. |
| `Gameplay/Quests.cs` | Quest, action, variable, tracking dan notifikasi. |
| `Gameplay/Startup.cs` | State awal serta pengaturan yang digabung secara transaksional. |
| `Gameplay/State.cs`, `Social.cs` | Inventory, chat lokal dan bot. |
| `Gameplay/WorldPosition.cs` | Posisi map dan checkpoint transform terverifikasi. |
| `Gameplay/Content.cs`, `Features.cs` | Konten terikat build dan handler fitur tambahan. |
| `Storage/ProfileStore.cs`, `DatabaseCommands.cs` | SQLite, savepoint transaksi, status dan backup. |

`server/` sekarang berisi data: descriptor, command ID, katalog, profil build, kontrak deklaratif dan schema SQL. `reference/python` merupakan arsip audit; tidak diimpor atau dijalankan oleh C#.

State login adalah `connected → account → role → map_ready → entered`. Request map memeriksa role, map dan fase. Tim harus memakai instance karakter yang dimiliki. UDP location hanya diterima setelah masuk world dan harus cocok dengan map sesi. Koordinat UE adalah centimeter, Z ke atas; rotasi scene adalah pitch/yaw/roll derajat.

Jaringan berjalan asynchronous. Akses satu koneksi SQLite diserialisasi dengan `ProfileStore.Sync`; reader ditutup sebelum query mengembalikan snapshot. Request aplikasi memakai transaksi dan savepoint bertingkat. Settings diperiksa setelah merge sebelum commit. Batas lokal: 16 koneksi, deadline TCP 45 detik, frame 4 MiB, dan replay window UDP 64 paket.

Handshake menghasilkan kunci sesi baru. AES-GCM memeriksa AAD dan sequence sebelum counter receive maju. Duplikat UDP terautentikasi mendapat acknowledgement cache yang sama. Disposal sesi diserialisasi dengan pemrosesan UDP.

Manifest memverifikasi hash descriptor/command/konten dan identitas build. Sebelas atribut protagonis laki-laki level 1 memakai integer rasio `1e-4` dari kalkulasi client yang diamati. Karakter/level lain ditolak; formula progression dan atribut monster tidak ditebak.

Log berisi command, schema, field yang hadir, jumlah elemen berulang, result code, event transport, dan stack exception internal. Payload chat, password, token serta private key sesi tidak dicetak. Error unsupported, request tanpa handler dan exception internal dibedakan.

Dependency dipin: [BouncyCastle.Cryptography 2.6.2](https://www.nuget.org/packages/BouncyCastle.Cryptography/2.6.2), [Google.Protobuf 3.33.5](https://www.nuget.org/packages/Google.Protobuf/3.33.5), [Microsoft.Data.Sqlite 10.0.10](https://www.nuget.org/packages/Microsoft.Data.Sqlite/10.0.10), dan [SQLitePCLRaw.bundle_e_sqlite3 3.0.2](https://www.nuget.org/packages/SQLitePCLRaw.bundle_e_sqlite3/3.0.2). Paket native SQLite dikunci terpisah agar tidak memakai dependency native lama yang ditolak pemeriksaan restore.
