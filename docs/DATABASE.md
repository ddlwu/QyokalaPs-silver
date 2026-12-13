# Integrasi SQLite

Semua state server mandiri memakai satu file SQLite, default `server/state/offline.sqlite3`. Modul `sqlite3` sudah termasuk Python; tidak perlu MySQL, PostgreSQL, ORM, atau server database tambahan.

## Alur integrasi

`ProfileStore` di `server/offline_application.py` memiliki satu koneksi dengan timeout lock 5 detik dan `PRAGMA foreign_keys=ON`. Koneksi itu diteruskan ke `WorldService`, `OfflineGameplay`, `OfflineState`, serta handler quest/chat/posisi. Operasi tulis memakai transaksi `with connection:` dan parameter SQL. Penanganan aplikasi berjalan pada event loop yang sama; koneksi ini tidak dibagikan ke worker thread.

`server/world_server.py --database PATH` memilih file untuk seluruh aplikasi. Path relatif dihitung dari working directory perintah. Direktori induk dibuat jika belum ada.

```powershell
.\.venv\Scripts\python.exe -B scripts\db_admin.py init --database "server/state/offline.sqlite3"
.\.venv\Scripts\python.exe -B scripts\db_admin.py status --database "server/state/offline.sqlite3"
```

`init` memakai kelas runtime yang sama untuk membuat tabel dan profil awal; bukan schema SQL tiruan. `status` membuka database read-only, menjalankan `PRAGMA quick_check`, dan menampilkan jumlah baris. Skema menggunakan `CREATE TABLE IF NOT EXISTS`; belum ada sistem migration lintas versi otomatis.

## Tabel dan pemiliknya

| Tabel | Data |
| --- | --- |
| `qy_player` | Role lokal, nama, nama kedua, dan map terakhir. |
| `qy_character` | Instance karakter yang dimiliki, ID karakter build, dan level. |
| `qy_team` | Snapshot `TeamData` protobuf dan active slot; mengacu ke role. |
| `offline_inventory` | Jumlah item per `(role,item)`, dengan batas jumlah dan `HoldLimit`. |
| `offline_chat_conversation` | Status percakapan dan read sequence per peer. |
| `offline_chat_message` | Pesan lokal dan sequence auto-increment. |
| `offline_quest` | Step aktif, activation, dan status selesai. |
| `offline_quest_action` | Progress action per quest. |
| `offline_quest_variable` | Nilai variable yang diminta untuk disimpan. |
| `offline_quest_track` | Quest yang dilacak per world map. |
| `offline_position` | Koordinat integer `x,y,z` per role dan map. |
| `local_feature_setting` | Pengaturan fitur, bahasa, dan pilihan map quest dalam bentuk BLOB. |
| `local_role` | Skema aplikasi account dasar yang juga dipakai oleh tes transport lokal. |

Profil world normal memakai `qy_player` dengan role lokal `1337`. Role ini adalah kebijakan offline satu profil. Instance karakter dan ID tim/slot dialokasikan server; ID konten seperti karakter/map diambil dari katalog build. Login name tidak membuat save slot atau akun multiplayer baru.

`qy_team.data` berisi protobuf `msg.TeamData`. Gunakan descriptor dari `ProtocolCatalog` saat membacanya. Jangan menganggap BLOB tersebut JSON atau mengedit byte secara langsung. Setiap perubahan tim divalidasi terhadap karakter yang dimiliki dan batas slot sebelum disimpan.

## Menambah fitur yang persisten

Ambil koneksi dari `ProfileStore`, bukan membuka database dengan path hard-coded di masing-masing handler. Pertahankan role ID pada key dan jalankan validasi sebelum transaksi. Contoh pola query untuk data yang sudah ada:

```python
def inventory_count(store, role_id, item_id):
    row = store.connection.execute(
        "SELECT count FROM offline_inventory WHERE role=? AND item=?",
        (role_id, item_id),
    ).fetchone()
    return row[0] if row else 0
```

Saat menambah tabel, sediakan primary key, constraint, transaksi, dan tes reopen database. Jika mengubah tabel yang sudah ada, buat migration eksplisit dan backup sebelum mengubah schema. Mengganti SQLite dengan database jaringan memerlukan perubahan repository/storage layer, transaksi/upsert, dan pengujian; mengganti URL saja belum didukung.

## Backup dan restore

Backup menggunakan SQLite backup API sehingga tetap merupakan snapshot database yang konsisten, termasuk transaksi yang sudah committed. Output baru wajib belum ada agar backup sebelumnya tidak tertimpa:

```powershell
.\.venv\Scripts\python.exe -B scripts\db_admin.py backup --output "logs/backups/save-01.sqlite3"
```

Untuk restore, hentikan server, simpan salinan database saat ini, lalu salin file backup ke path `--database` yang akan dipakai. Jalankan `status` untuk memeriksa integritas sebelum startup. Hindari mengganti file database saat server atau editor masih membuka write transaction.

Tidak ada importer otomatis dari format save backend lain. Snapshot mandiri membuat state karakter/tim sendiri; file database pemain dan backup runtime tidak disertakan dalam Git.

## Pemeriksaan manual read-only

```python
import sqlite3
from contextlib import closing
from pathlib import Path

path = Path("server/state/offline.sqlite3").resolve()
with closing(sqlite3.connect(path.as_uri() + "?mode=ro", uri=True)) as db:
    print(db.execute("PRAGMA quick_check").fetchall())
    print(db.execute("SELECT id,map FROM qy_player").fetchall())
    print(db.execute("SELECT role,item,count FROM offline_inventory LIMIT 10").fetchall())
```

Database menyimpan chat dan progress lokal. `.gitignore` mengabaikan state, SQLite, log, dump, dan backup agar data runtime tidak ikut commit.
