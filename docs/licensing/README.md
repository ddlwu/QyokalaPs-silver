# Qyokala Community License 1.0

Lisensi ini ditetapkan oleh pemegang hak pada **13 Desember 2026** setelah
persetujuan naskah. Naskah resmi lengkap berada di [LICENSE](../../LICENSE).
Identitasnya adalah `LicenseRef-Qyokala-Community-1.0`.

Ini lisensi custom source-available. Source tersedia untuk dipelajari dan
dikembangkan sesuai ketentuannya; pembatasan komersial berarti lisensi ini
bukan open source menurut [Open Source Definition](https://opensource.org/osd).
Lisensi ini bukan AGPL, GPL, atau PolyForm yang tidak diubah.

## Penggunaan komunitas

| Kegiatan | Ketentuan |
| --- | --- |
| Penggunaan dan modifikasi pribadi secara lokal | Boleh secara nonkomersial. Modifikasi yang hanya digunakan sendiri secara lokal tidak wajib dipublikasikan. |
| Membagikan fork gratis | Boleh; penerima harus memperoleh source lengkap, perubahan dan kebutuhan build dengan lisensi yang sama. |
| Mengoperasikan server gratis bagi orang lain | Boleh; setiap pengguna harus ditawari source lengkap versi yang benar-benar dijalankan. |
| Donasi sukarela tanpa imbalan | Boleh, termasuk donasi berkala yang tetap sukarela. |
| Donasi yang membeli VIP, item, fitur atau prioritas | Dilarang; bukan Donasi Sukarela menurut lisensi. |
| Menjual build, installer, akses, akun, langganan atau hosting berbasis project | Tidak diizinkan oleh lisensi komunitas. |
| Monetisasi melalui iklan, sponsorship berbayar atau afiliasi | Tidak diizinkan oleh lisensi komunitas. |

Nominal donasi tidak dibatasi. Lisensi juga tidak otomatis membatasinya sebesar
biaya hosting. Namun akses, fitur dan prioritas layanan tidak boleh bergantung
pada donasi, dan pembayaran terselubung tidak menjadi sah hanya karena disebut
donasi. Ucapan terima kasih sederhana tanpa iklan atau manfaat yang dibeli
diperbolehkan. Ketentuan lengkap ada pada bagian 3–4 LICENSE.

## Source lengkap

Distribusi harus memberikan source lengkap kepada penerima pada saat yang
sama. Layanan jaringan harus menawarkan akses source versi yang dijalankan,
bukan hanya tautan ke source upstream yang berbeda dari versi server.

Source meliputi perubahan, script build, informasi versi dependency dan
template konfigurasi yang diperlukan. Credential, private key, informasi
pemain, log, database pribadi serta aset pihak ketiga yang tidak berhak
didistribusikan tidak wajib dibuka. Pengecualian tersebut tidak membolehkan
penahanan kode yang dicakup atau petunjuk build tanpa rahasia.

Pemberitahuan hak cipta/lisensi tetap disertakan, perubahan diidentifikasi,
dan fork tidak boleh mengaku sebagai project resmi atau mendapat dukungan
pengembang asli tanpa hak untuk menyatakan demikian.

## Pengecualian komersial pengembang asli

Pengembang asli yang dimaksud adalah individu **lvmqay (Qyokala)** pada
[repository asli](https://github.com/lvmqay/QyokalaPs-silver). Menjadi pembuat
fork, kontributor, maintainer atau operator server tidak memberikan status
atau pengecualian komersial tersebut.

Pengembang asli tetap dapat menjual atau memonetisasi materi miliknya maupun
materi yang secara terpisah telah memperoleh izin komersial yang cukup.
Ketentuan ini tidak memindahkan hak cipta pihak lain dan tidak otomatis
memberikan hak komersial atas kontribusi luar, tambahan fork, dependency,
client game atau materi game. Izin tambahan kontributor harus disepakati
secara tegas; lisensi ini tidak menyisipkan pengalihan hak atau CLA otomatis.

## Cakupan dan dokumen lain

Kode backend dan adapter koneksi client, script, tes dan dokumentasi original dicakup sebatas hak yang
dimiliki atau dikuasakan kepada Pemberi Lisensi. `server/protocol/` dan
`server/content/` dikecualikan secara default, kecuali suatu file asli secara
terpisah dan tegas diidentifikasi sebagai dicakup. Pengecualian tersebut bukan
izin baru atau pembatasan tambahan atas hak dari lisensi lain atau hukum.

Metadata hasil analisis client pada `client_bridge/include/bridge/BuildProfile.h`,
`client_bridge/build-profile-provenance.json` dan `client_bridge/manifests/`
memiliki pengecualian yang sama. Dependency pada `client_bridge/third_party/`
tetap memakai lisensi asalnya.

Dependency dan materi pihak ketiga mempertahankan ketentuan masing-masing;
lihat [THIRD_PARTY_NOTICES.md](../../THIRD_PARTY_NOTICES.md). Dokumen ini adalah
penjelasan berbahasa Indonesia. Jika ringkasan berbeda dari naskah resmi,
gunakan ketentuan lengkap dalam [LICENSE](../../LICENSE).
