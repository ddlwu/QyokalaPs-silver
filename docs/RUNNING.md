# Menjalankan backend

Build client acuan adalah 1.0.1.1. Backend dapat berjalan tanpa game; koneksi game memerlukan bootstrap lokal yang cocok. Server tidak mengubah instalasi official.

## Build dan start

Gunakan .NET SDK 10.0.302 dari root checkout:

```powershell
dotnet restore QyokalaPs-silver.slnx --locked-mode
dotnet build QyokalaPs-silver.slnx -c Release --no-restore
dotnet run --project tests/Qyokala.Server.Tests -c Release --no-restore
.\Start-Private-Server.cmd
```

Jangan menjalankan backend Python atau relay lama pada port yang sama. Jika bind gagal, server baru membersihkan listener miliknya dan tidak menghentikan proses lain.

Launcher memakai `publish/win-x64/Qyokala.Server.exe` bila tersedia. Setelah mengubah source, publish ulang agar tidak menjalankan executable lama. Alternatif pengembangan adalah `dotnet run --project src/Qyokala.Server -c Release -- ...`.

## Publish Windows mandiri

```powershell
dotnet publish src/Qyokala.Server -c Release -r win-x64 --self-contained true -o publish/win-x64
.\publish\win-x64\Qyokala.Server.exe --database server/state/offline.sqlite3
```

Seluruh folder publish diperlukan, termasuk `data`, library SQLite native dan runtime .NET yang dibundel. Python dan instalasi runtime .NET tambahan tidak diperlukan pada PC tujuan.

## Opsi

```powershell
dotnet run --project src/Qyokala.Server -c Release -- --ports 30000-30060 --gate-port 30014 --http-port 31080 --database server/state/offline.sqlite3 --capture logs/session-csharp.jsonl
```

| Opsi | Perilaku |
| --- | --- |
| `--database PATH` | Satu SQLite untuk seluruh state; path relatif terhadap working directory. |
| `--capture PATH` | JSONL; default timestamp di `logs/`. |
| `--ports SPEC` | Maksimum 64 port TCP/UDP, misalnya `30014` atau `30000-30060`. |
| `--gate-port PORT` | Harus termasuk port listener. |
| `--http-port PORT` | Harus berbeda dari gate. |
| `--data DIR` | Direktori data; default `data` di samping assembly. |
| `--stop-after SECONDS` | Smoke test 1–3600 detik. |
| `--check` | Memeriksa HTTP proses aktif; bukan bukti gameplay. |
| `--no-udp-heartbeat-ack` | Diagnostik; acknowledgement aktif secara default. |

**Ctrl+C** menutup layanan dengan tertib. File `<database>.lock` mencegah dua runtime C# memakai save yang sama; lock OS dilepas saat proses menutup handle. Keberadaan file setelah exit tidak membuktikan proses masih berjalan. Mekanisme ini tidak mengunci backend Python lama yang belum memakainya.

## Save dan hasil pemeriksaan

Hentikan server lama lalu gunakan C# backup CLI sebelum mencoba save lama. Schema versi nol dari Python diterima tanpa reset progres. Pilih file database baru untuk cerita dari awal. Perintah lengkap ada di [DATABASE.md](DATABASE.md).

`SERVER_READY` berarti listener aktif; `TRANSPORT_ESTABLISHED` berarti handshake selesai. Periksa `result_code` pada `APPLICATION_REPLIED`: nonzero tetap berarti operasi ditolak. `APPLICATION_INCOMPLETE` berarti belum ada handler. `UDP_LOCATION_PERSISTED` membuktikan laporan posisi tersimpan, bukan otomatis membuktikan input gerak berhasil.

Jalur DLL dengan resource dari instalasi asal sudah berhasil masuk map prolog; panduan dan batasnya ada di [CLIENT-CLEAN.md](CLIENT-CLEAN.md). Source adapter ada di `client_bridge/`. Jalankan `Build-ClientBridge.cmd`, kemudian `Start-Private-Client.cmd` saat backend siap dan launcher official terbuka dengan game tertutup. Script client akan meminta folder instalasi. Client staging lama masih memiliki ekstensi Lua; `/battle` bergantung pada ekstensi itu dan belum menggantikan native combat. Error asset/subtitle/audio perlu dipisahkan dari error protokol; sukses transport tidak melengkapi resource yang belum tersedia.
