# Referensi sebelum migrasi

`python/` adalah implementasi sebelum migrasi dan unit test-nya, disimpan untuk audit serta pembentukan fixture regresi sintetis. Source produksi berada di `src/Qyokala.Server`. Launcher utama, administrasi SQLite, transport, HTTP dan gameplay berjalan di C#; tidak memanggil Python.

Data protokol/konten bersama berada di `server/`. Untuk membentuk ulang fixture pengembangan secara opsional:

```powershell
python -m pip install -r reference/python/requirements.txt
python -B scripts/development/build_parity_fixture.py
```

Fixture yang di-commit sudah cukup untuk menjalankan pengujian C# tanpa Python. Hash dan hasil capture game lama tidak menjadi bukti kompatibilitas client bersih.
