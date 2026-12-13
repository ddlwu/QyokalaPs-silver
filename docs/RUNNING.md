# Menjalankan QyokalaPs-silver

Jalankan seluruh perintah dari root repository. Snapshot ini diuji dengan Python 3.13 pada Windows 11. Paket runtime dipin di `server/requirements.txt`.

## Instalasi

```powershell
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r server\requirements.txt
```

Gunakan executable Python virtual environment secara langsung; aktivasi shell tidak diperlukan.

## Start, check, dan stop

```powershell
.\Start-Private-Server.cmd
```

Atau:

```powershell
.\.venv\Scripts\python.exe -B server\world_server.py
```

Proses yang sama menjalankan HTTP bootstrap dan seluruh gate TCP/UDP. Database dibuat di `server/state/offline.sqlite3`. Skema profil dasar dibuat saat startup; skema gameplay/karakter/tim dibuat saat aplikasi world diinisialisasi. Untuk membuat seluruh skema sebelum koneksi pertama:

```powershell
.\.venv\Scripts\python.exe -B scripts\db_admin.py init
```

Jalankan pemeriksaan HTTP dari terminal kedua:

```powershell
.\.venv\Scripts\python.exe -B server\world_server.py --check
```

`http_ready: true` membuktikan bootstrap merespons, bukan bahwa seluruh gameplay sudah berfungsi. Pemeriksaan handshake dan world flow tersedia di test suite.

Tekan **Ctrl+C** pada terminal server untuk berhenti. Shutdown menutup koneksi milik server dan menghapus marker `server/state/managed_stack.json`. Server menolak startup jika marker masih ada. Jika sebelumnya terjadi penghentian paksa, baca PID pada marker dan pastikan proses itu benar-benar sudah berhenti sebelum memindahkan marker lama.

## Konfigurasi port dan database

```powershell
.\.venv\Scripts\python.exe -B server\world_server.py `
  --ports 33200-33202 `
  --gate-port 33201 `
  --http-port 33280 `
  --database "server/state/dev.sqlite3"
```

`--gate-port` wajib termasuk dalam `--ports`, maksimum 64 port gate, dan port HTTP harus berbeda. Endpoint bind ke loopback. Hentikan instance lama sebelum menjalankan instance baru dari checkout yang sama. Mengganti port yang diiklankan server juga memerlukan konfigurasi bootstrap client yang sesuai.

```powershell
.\.venv\Scripts\python.exe -B server\world_server.py --http-port 33280 --ports 33200-33202 --gate-port 33201 --check
```

Pilihan tambahan:

| Opsi | Kegunaan |
| --- | --- |
| `--database PATH` | Memilih file SQLite; tidak membaca credential dari game. |
| `--capture PATH` | Memilih file log JSONL metadata transport. |
| `--stop-after 10` | Menjalankan smoke test dengan durasi terbatas, 1–3600 detik. |
| `--no-udp-heartbeat-ack` | Menonaktifkan ACK UDP untuk diagnosis. |

## Menghubungkan client

Gunakan client build 1.0.1.1 yang kompatibel. Bootstrap client harus mengarah ke HTTP lokal di atas, lalu memakai endpoint gate yang diberikan server. Repository ini tidak menyertakan client, launcher game, mod, atau tooling untuk mengubah instalasi game. Tanpa pengaturan bootstrap tersebut, tombol login game tetap dapat menuju layanan lain.

`server/build_profile.json` memusatkan identitas build dan daftar map yang pernah diverifikasi dalam tabel lokal. File itu bukan bukti bahwa setiap paket map tersedia pada client pengguna. Perubahan versi atau archive memerlukan pemeriksaan ulang; jangan mengganti hash untuk memaksa kompatibilitas.

## Log dan kegagalan umum

Log default: `logs/<UTC>-gate.jsonl`. Log mencatat command, tipe kejadian, connection ID, dan field yang hadir; tidak menyimpan body aplikasi atau credential akun. `APPLICATION_INCOMPLETE` berarti handler belum tersedia. `TCP_REJECTED` berarti frame/sesi ditolak. `APPLICATION_INTERNAL_ERROR` menunjukkan bug aplikasi yang perlu ditelusuri dari traceback terminal.

| Gejala | Pemeriksaan |
| --- | --- |
| `ModuleNotFoundError` | Jalankan Python dari `.venv` dan pasang requirements. |
| `Address already in use` | Periksa proses yang memakai port; server tidak menghentikan proses lain. |
| Marker instance lama | Cocokkan PID dan pastikan prosesnya sudah berhenti. |
| `database is locked` | Tutup editor/transaksi database yang menahan write lock; timeout SQLite adalah 5 detik. |
| Identitas katalog/protokol gagal | Pulihkan pasangan manifest dan data dari commit yang sama. |
| Game menunggu paket tertentu | Cocokkan log command; handshake sukses belum membuktikan handler gameplay tersedia. |

## Verifikasi source

```powershell
.\.venv\Scripts\python.exe -B -m unittest discover -s server -p "test_*.py"
.\.venv\Scripts\python.exe -B scripts\db_admin.py status
```

Tes world mandiri memeriksa session terenkripsi, urutan masuk map, role/karakter yang sesuai, kepemilikan tim, persistensi setelah reopen, dan `/give all`. Pengujian client nyata pada backend mandiri tetap merupakan langkah verifikasi berikutnya.
