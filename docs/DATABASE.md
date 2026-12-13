# Integrasi database

Backend C# memakai satu file **SQLite**, default `server/state/offline.sqlite3`. `Microsoft.Data.Sqlite` digunakan langsung tanpa ORM atau service database tambahan. Library native disertakan dalam publish Windows.

## Koneksi dan transaksi

`Storage/ProfileStore.cs` membuka koneksi dengan `ForeignKeys=true`, timeout 5 detik dan pooling nonaktif. Gate menyerialisasi akses dengan `ProfileStore.Sync`. Query mengembalikan snapshot dan menutup reader; SQL memakai parameter `$p0`, `$p1`, dan seterusnya.

Schema idempotent ada di `server/schema.sql`. Save Python dengan `PRAGMA user_version=0` diterima, lalu versi ditetapkan ke `1`. Versi di atas `1` ditolak. Perubahan schema berikutnya tetap memerlukan migration eksplisit dan backup.

Transaksi memakai savepoint bertingkat melalui `ProfileStore.Atomic`. Request aplikasi dibungkus transaksi. Settings diperiksa setelah merge; kegagalan membatalkan nilai dan versi sekaligus.

Contoh query dari handler yang sudah berada di bawah lock aplikasi:

```csharp
var row = db.Query(
    "SELECT count FROM offline_inventory WHERE role=$p0 AND item=$p1",
    roleId, itemId).FirstOrDefault();
long count = row?.I("count") ?? 0;
```

Handler persisten memakai instance `ProfileStore` yang sama, menjaga role pada key dan memvalidasi nilai sebelum menulis. Mengganti SQLite menjadi database jaringan memerlukan migrasi storage/query/transaksi, bukan hanya connection string.

## Tabel

| Tabel | Isi |
| --- | --- |
| `qy_player` | Role lokal, nama dan map terakhir. |
| `qy_character` | Instance karakter, role, ID konten dan level. |
| `qy_team` | BLOB protobuf `msg.TeamData` dan active slot. |
| `qy_setting_version`, `qy_setting_module` | Versi pengaturan per role/modul. |
| `qy_setting_entry`, `qy_custom_setting` | Nilai BLOB dan versi custom setting. |
| `offline_inventory` | Jumlah item per role/ID sesuai `HoldLimit`. |
| `offline_chat_conversation`, `offline_chat_message` | Percakapan lokal, read sequence dan pesan. |
| `offline_quest` | Task, step, activation dan status selesai. |
| `offline_quest_action`, `offline_quest_variable` | Progress action dan variable persisten. |
| `offline_quest_track` | Quest per world ID `C_WorldData`, bukan ID package map. |
| `offline_position` | Koordinat integer centimeter, Z ke atas. |
| `local_feature_setting` | Bahasa, pilihan fitur dan map quest. |
| `local_role` | Tabel kompatibilitas aplikasi account lama. |

Role `1337`, tim dan slot adalah kebijakan satu profil lokal. ID konten berasal dari katalog build. Login name bukan akun multiplayer. Profil baru membuat protagonis laki-laki level 1 dan quest pembuka; profil lama tidak di-reset. BLOB tim dibaca dengan descriptor build, bukan dianggap JSON.

Batas settings lokal: 32 modul, 256 key per modul, 256 custom key, 4096 byte per nilai dan total nilai 1 MiB. Ini kebijakan penyimpanan server, bukan batas official yang diklaim dari client.

## Administrasi C#

Setelah build:

```powershell
dotnet src/Qyokala.Server/bin/Release/net10.0/Qyokala.Server.dll db init --database server/state/offline.sqlite3
dotnet src/Qyokala.Server/bin/Release/net10.0/Qyokala.Server.dll db status --database server/state/offline.sqlite3
dotnet src/Qyokala.Server/bin/Release/net10.0/Qyokala.Server.dll db backup --database server/state/offline.sqlite3 --destination logs/backups/save-01.sqlite3
```

Executable hasil publish menerima argumen `db` yang sama. `init` membuat schema; profil dibuat ketika sesi aplikasi pertama dibentuk. `status` membuka read-only, memeriksa integritas dan menghitung tabel utama. `backup` memakai SQLite backup API lalu `quick_check`; tujuan harus belum ada.

Migrasi tanpa menyentuh save asal:

```powershell
# Hentikan backend lama terlebih dahulu.
.\publish\win-x64\Qyokala.Server.exe db backup --database server/state/save-lama.sqlite3 --destination server/state/save-csharp.sqlite3
.\publish\win-x64\Qyokala.Server.exe db status --database server/state/save-csharp.sqlite3
.\publish\win-x64\Qyokala.Server.exe --database server/state/save-csharp.sqlite3
```

Restore dilakukan setelah server ditutup. Pertahankan backup save saat ini, pilih backup dengan integritas valid, lalu jalankan memakai file tersebut atau salinan baru. Jangan mengganti file di bawah koneksi aktif. Tidak ada importer otomatis save backend lain. Save, chat, log dan backup diabaikan Git.
