# Arsitektur server mandiri

Satu proses Python menjalankan HTTP bootstrap dan gate TCP/UDP. Application layer memanggil layanan world dan fitur secara langsung. Tidak ada protokol adapter ke executable backend lain.

```mermaid
flowchart LR
    Client[Client build 1.0.1.1] -->|bootstrap HTTP| HTTP[offline_http]
    Client -->|TCP terenkripsi / UDP| Gate[OfflineGate]
    Gate --> World[WorldService]
    Gate --> Gameplay[Quest / chat / inventory / position]
    Gate --> Features[Build feature handlers]
    World --> DB[(SQLite)]
    Gameplay --> DB
    Features --> DB
```

| Source | Tanggung jawab |
| --- | --- |
| `world_server.py` | CLI, lifecycle proses, log dan HTTP task. |
| `offline_server.py` | Koneksi, handshake, framing, sequence dan routing aplikasi. |
| `silvernet_session.py`, `silvernet_frames.py`, `silvernet_udp.py` | Kontrak transport yang diverifikasi untuk build acuan. |
| `silvernet_protocol.py` | Memuat descriptor protobuf dan command ID dengan hash validation. |
| `world_service.py` | State machine account/role/map serta penyimpanan karakter/tim mandiri. |
| `offline_gameplay.py` | Dispatcher quest, sosial, inventory, tim dan posisi. |
| `offline_application.py` | Pemilik koneksi SQLite dan aplikasi account dasar. |
| `offline_content.py` | Validasi katalog konten build, tanpa data save pengguna. |
| `scripts/db_admin.py` | Init, status read-only dan SQLite backup API. |

Urutan masuk world: `connected → account → role → map_ready → entered`. Role ID, map ID, dan urutan fase diperiksa pada request map. Snapshot tim hanya diterima jika instance dan karakter benar-benar dimiliki profil. State yang dibaca kembali dari SQLite divalidasi sebelum digunakan.

`server/protocol` dan `server/content` berisi metadata/data interoperabilitas build. Manifest memverifikasi pasangan data yang dipakai. Resource key, executable client, assets archive, capture pribadi, serta source mod tidak menjadi bagian repository.

Database runtime baru terpisah dari workspace pengembangan lama. Hasil runtime client pada implementasi terdahulu tidak dipakai sebagai bukti bahwa application server mandiri ini sudah playable. Dukungan handler dan kesiapan bootstrap harus dinilai terpisah dari pengujian client nyata.
