# Photobox Natal Remaja Naposo HKBP Lontar 2026

## Konteks
Aplikasi photobox untuk acara Natal Remaja Naposo gereja HKBP Lontar, 19 Desember 2026.
Berjalan lokal di satu laptop operator. Tamu berfoto beberapa kali, memilih foto mana yang masuk
ke template, lalu scan QR untuk melihat dan download foto berbingkai beserta semua foto aslinya di HP.
Anggaran nol: tidak ada cloud storage, database, atau layanan berbayar.

## Arsitektur
- `web/`: Vue 3 + Vite + JavaScript, Composition API dengan `<script setup>`.
  Semua logika photobox ada di sini: akses kamera, hitung mundur, pengambilan foto,
  penyusunan template di `<canvas>`, dan pembuatan QR (library `qrcode`).
- `server/`: ASP.NET Core minimal API (pakai versi .NET SDK yang terinstal, cek `dotnet --version`).
  Hanya bertugas menyimpan foto ke disk dan menyajikan halaman download.
- Build Vue masuk ke `server/wwwroot` (atur `build.outDir` di vite.config.js).
- Saat development, Vite mem-proxy `/api` ke `http://localhost:4000`.

## Model dua port (WAJIB, ini batas keamanan)
Kestrel mendengarkan di `http://localhost:4000` dan `http://localhost:3000`.
- Port 4000 = ADMIN. Menyajikan aplikasi Vue dan semua `/api/*`. Di laptop tanpa kunci (hanya localhost).
  Port 4000 boleh dibuka ke internet HANYA jika `AdminSecret` diisi (lihat "Kunci admin") dan HANYA lewat HTTPS.
- Port 3000 = PUBLIK, di-forward ke internet lewat VS Code Ports (Dev Tunnels).
  Hanya boleh mengakses: GET `/` (diubah ke `/cari` di middleware), `/cari`, `/p/{id}`, `/f/{id}`, `/d/{id}`, `/s/{id}`, `/e/{id}`, `/e/{id}/session`,
  GET aset editor tamu di `/g/...` (tanpa `..`, termasuk template aktif di `/g/templates/custom/...`), dan POST `/e/{id}/bingkai`. Aplikasi admin dan `/api` tetap 404.
- Di VPS (Docker, lihat `DEPLOY.md`): server memakai `ListenAnyIP=true` di dalam container. Caddy (port 80/443,
  HTTPS otomatis) meneruskan `PHOTOBOX_SITE` ke port 3000 dan `PHOTOBOX_ADMIN_SITE` ke port 4000.
  Port 4000 mentah hanya di-publish ke `127.0.0.1` host (cadangan via SSH tunnel); jangan pernah `"4000:4000"`.
- Penjagaan dilakukan di middleware berdasarkan `HttpContext.Connection.LocalPort`.
  Request lewat port 3000 ke path lain wajib mendapat 404, termasuk file statis Vue.
- Jangan pernah mengandalkan header Host untuk penjagaan ini.

## Kunci admin
- Config `AdminSecret` (env; di Docker diisi dari `ADMIN_SECRET` di file env VPS). Kosong = tanpa kunci (laptop).
  Diisi = minimal 16 karakter (server menolak menyala jika lebih pendek). Logika di `server/AdminAuth.cs`.
- Saat aktif, SEMUA request ke port 4000 butuh login, kecuali `/login`: `/api/*` dapat 401, GET lain di-redirect
  ke `/login`. Port 3000 tidak terpengaruh (dan `/login` di port 3000 tetap 404).
- `POST /login` (form `secret`) memberi cookie `photobox_admin` (HttpOnly, SameSite=Strict, 30 hari) berisi token
  HMAC yang ditandatangani kunci turunan AdminSecret, bukan kuncinya sendiri. Mengganti AdminSecret membatalkan
  semua token. `POST /logout` menghapus cookie. Cookie `photobox_signed_in=1` hanya penanda untuk UI.
- Kunci dibandingkan dengan waktu konstan; tiap kunci salah ditunda 1 detik; 10 salah dalam 10 menit = terkunci sementara.

## Kontrak API (jangan diubah tanpa persetujuan)
Admin (port 4000):
- `POST /api/photos`: body berupa JPEG mentah, `Content-Type: image/jpeg`.
  Respons: `{ "id": string, "url": string | null }`. `url` bernilai null jika URL publik belum diatur.
- `GET /api/config`: `{ "publicBaseUrl": string | null }`
- `PUT /api/config`: body `{ "publicBaseUrl": string | null }`, bisa diubah saat runtime tanpa restart.
- `GET /api/photos`: daftar foto terbaru (id, waktu dibuat).
- `POST /api/sessions`: body `{ "main": string, "photos": string[] }` berisi id foto yang sudah di-upload
  (`main` = foto berbingkai, `photos` = semua foto asli sesi itu).
  Respons: `{ "id": string, "url": string | null, "code": string }`; `url` mengarah ke `/s/{id}` (null jika URL publik
  belum diatur); `code` = kode 6 angka acak untuk mencari foto di halaman utama domain tamu.
- `GET /api/sessions?limit=&q=`: daftar sesi terbaru (id, main, photoCount, createdAt, editAllowed, editsUsed, code),
  untuk galeri operator. `q` menyaring sesi yang kodenya diawali angka itu.
- `PUT /api/sessions/{id}/edit`: body `{ "allowed": bool }`. Izinkan/cabut izin tamu mengedit sendiri.
  Respons `{ "editAllowed", "editsUsed", "maxEdits" }`. Menyalakan izin lagi mengulang jatah ke 0.

Monitor admin (halaman `GET /monitor` = `wwwroot/monitor.html`, sumber `web/monitor.html` + `web/src/monitor/`):
- Bagian "Bingkai foto" (dibuka-tutup) menampilkan semua template bawaan + buatan designer yang aktif, dikelompokkan
  per `group`; gambar baru dimuat saat bagian itu dibuka (`loadTemplateList()` di `web/src/lib/templates.js`).
- `GET /api/stats`: `{ sessions, sessionsToday, photos, photoBytes, loosePhotos, loosePhotoBytes,
  diskTotalBytes, diskFreeBytes, lastSessionAt }` (di-cache 5 detik).
- `GET /api/sessions/{id}`: detail `{ id, createdAt, folder, main, photos, previousMains, editAllowed, editsUsed, code }`.
- `GET /api/sessions/{id}/zip` dan `GET /api/sessions/zip?ids=a,b,c`: ZIP streaming (tanpa buffer di RAM/disk).
- `DELETE /api/sessions/{id}`: hapus permanen satu sesi.
- `DELETE /api/photos/{id}`: hapus permanen satu foto (foto lepas, foto asli, atau versi lama); foto berbingkai
  utama sesi ditolak 409 (hapus sesinya saja).
- `DELETE /api/photos/loose`: hapus foto lepas yang berumur > 15 menit. Respons `{ deleted }`.

Designer bingkai (halaman `GET /designer` = `wwwroot/designer.html`, sumber `web/designer.html` + `web/src/designer/`):
- `GET /api/templates`: daftar template buatan designer `{ id, name, width, height, slots, mode, active, createdAt, updatedAt }`.
  `slots[]` = `{ x, y, w, h, cut, radius }`; `cut` "dark" (hanya piksel hitam di kotak dijadikan transparan) atau
  "rect" (seluruh kotak dikosongkan, `radius` = sudut membulat). `mode` "auto" atau "manual".
- `POST /api/templates` dan `PUT /api/templates/{id}`: multipart `meta` (JSON `{ name, slots, mode, active }`),
  `frame` (PNG dengan lubang transparan, dibuat di browser), `source` (PNG asli; wajib saat membuat). 1–8 slot, PNG maks 15 MB / 6000 px.
- `PUT /api/templates/{id}/active` (`{ active }`), `DELETE /api/templates/{id}`,
  `GET /api/templates/{id}/frame` dan `/source` (PNG untuk halaman designer).
- Template AKTIF disajikan di `/templates/custom/index.json`, `/templates/custom/{id}.json|png` (port admin) dan
  di bawah `/g/` yang sama (editor tamu, port publik). `web/src/lib/templates.js` menggabungkannya dengan index.json bawaan.
  Data: `{StorageDir}/templates/{id}.png`, `{id}.source.png`, `{id}.json` (logika di `server/TemplateStore.cs`).
- Desain dari Canva selalu menandai lubang foto dengan kotak hitam pekat; pengolahannya (deteksi, tongkat ajaib,
  tepi anti-alias jadi semi-transparan) ada di `web/src/designer/frameCut.js`.

Publik (port 3000):
- `GET /` dan `GET /cari?k={kode}`: halaman utama domain tamu = cari foto dengan kode 6 angka (spasi/tanda
  hubung boleh). Kode cocok = redirect 302 ke `/s/{id}`. Tidak ada daftar sesi.
  Percobaan GAGAL dibatasi `SearchLimiter.cs`: 10 per 10 menit per IP dan 300 per 10 menit total (lalu 429).
  IP diambil dari `X-Forwarded-For` (entri terakhir) hanya jika koneksi datang dari alamat lokal/privat (Caddy/tunnel).
- `GET /p/{id}`: halaman HTML mobile-friendly berisi foto, tombol "Download Foto",
  dan petunjuk untuk iPhone (tekan lama lalu Simpan ke Foto).
- `GET /f/{id}`: file JPEG inline.
- `GET /d/{id}`: file JPEG sebagai attachment, nama file `natal-naposo-{id}.jpg`.
- `GET /s/{id}`: halaman sesi berisi foto berbingkai + tombol "Download Foto", kode 6 angka sesi itu, tombol "Edit Foto Sendiri"
  (hanya jika izin edit aktif), semua foto asli sesi itu, dan "Versi sebelumnya" (foto berbingkai lama).

Edit oleh tamu (port 3000; hanya jika admin mengizinkan sesi itu, maksimal `PhotoStore.MaxGuestEdits` = 5 kali simpan):
- `GET /e/{id}`: halaman editor tamu (`wwwroot/g/guest.html`); tanpa izin di-redirect ke `/s/{id}`.
- `GET /e/{id}/session`: `{ "allowed", "editsLeft", "main", "photos": string[] }`.
- `POST /e/{id}/bingkai`: JPEG mentah hasil edit. Respons `{ "main", "editsLeft" }`; 403 jika izin tidak aktif.
  Setelah jatah habis, izin otomatis mati.
- Editor tamu dibuild terpisah (`web/guest.html`, `web/vite.guest.config.js`, base `/g/`) supaya port publik
  tidak pernah menyajikan kode aplikasi admin. `npm run build` menjalankan kedua build.

## Aturan data
- ID foto: 16 karakter hex huruf kecil dari `RandomNumberGenerator`. Validasi dengan regex `^[a-f0-9]{16}$`
  di SETIAP route yang menerima id, sebelum menyentuh file system.
- Foto yang baru di-upload disimpan sementara di `server/photos/{id}.jpg`. Saat `POST /api/sessions`,
  semua foto sesi dipindahkan ke satu folder per sesi:
  `server/sessions/{kode}_{yyyy-MM-dd_HH-mm-ss}/` (jika bentrok diberi akhiran `-2`, `-3`, ...) berisi
  `bingkai.jpg`, `foto-01.jpg`, `foto-02.jpg`, ... dan `session.json` (id sesi, kode, pemetaan id foto ke nama file).
  Logika ini ada di `server/PhotoStore.cs`. Folder format lama (`{waktu}_{sessionId}/`, `@{instagram}_{waktu}/`,
  `tanpa-ig_{waktu}/`) tetap dibaca. Indeks memakai id di `session.json`.
- Kode sesi: 6 angka dari `RandomNumberGenerator` (`SessionCode`), unik antar sesi. Sesi lama tanpa kode
  (atau kode bentrok) otomatis diberi kode baru saat server menyala, lalu disimpan ke `session.json`.
- URL publik tetap memakai id foto; lokasi file dicari lewat indeks di memori yang dibangun saat server menyala.
  Foto yang sudah masuk sesi tidak boleh dipakai di sesi lain.
- Id sesi memakai format dan validasi yang sama dengan id foto. Isi `session.json` divalidasi ulang saat dibaca:
  semua id lolos regex dan nama file harus `bingkai.jpg`, `bingkai-edit-NN.jpg`, atau `foto-NN.jpg` (tidak bisa keluar folder).
- Hasil edit tamu disimpan sebagai `bingkai-edit-NN.jpg` dan menjadi `main`; versi sebelumnya masuk `previousMains`.
  `bingkai.jpg` asli dari kiosk tidak pernah ditimpa. `session.json` ditulis lewat file sementara (atomik).
- Sesi format lama (`server/sessions/{id}.json` + foto di `server/photos/`) dipindahkan otomatis ke format folder
  saat server menyala.
- Satu-satunya halaman publik yang menampilkan lebih dari satu foto adalah `/s/{id}`, dan isinya hanya
  foto dari sesi itu. Tidak ada halaman publik yang menampilkan daftar semua foto atau semua sesi.

## Format template
Template ada di `web/public/templates/`. Setiap template terdiri dari PNG frame dengan
lubang transparan dan file JSON:
```json
{ "id": "natal-2x3", "name": "Natal Naposo 2x3", "group": "natal-2x3", "frame": "/templates/natal-2x3.png",
  "width": 1200, "height": 1800,
  "slots": [{ "x": 40, "y": 80, "w": 540, "h": 400 }] }
```
`group` (opsional, default = `id`) = id desain asal: varian dengan jumlah foto lain (mis. `rena-grid-santa-2foto`)
memakai group yang sama. Beranda menampilkan satu kartu per group; editor hanya menawarkan template yang jumlah
slotnya ≤ jumlah foto sesi, dan memilih varian dari group bingkai pilihan tamu (`pickTemplate`).
Desain dari rekan (Canva) ada di `tools/template-originals/`; varian 2 foto hanya untuk desain grid.
Daftar template dibaca dari `web/public/templates/index.json` (array berisi path file JSON), ditambah template
aktif buatan halaman designer (`/templates/custom/index.json`). Beranda kiosk memuat ulang daftar setiap kembali ke beranda.
Foto digambar dengan crop cover (default di tengah; tamu bisa menggeser posisi crop di editor).
Filter opsional hanya mengenai foto, lalu PNG frame digambar di atasnya. Hasil akhir berupa JPEG kualitas 0.92.

## Alur sesi
Beranda (preview template, tombol Mulai) → pilih jumlah foto (`MAX_SHOTS` = 8; hanya jumlah yang punya bingkai
muat yang ditampilkan; timer 30 detik lalu kembali ke beranda) → tutorial bersiap 15 detik (bisa dilewati) →
N foto dengan hitung mundur 5 detik per foto → pilih retake (timer 20 detik; sekali, maksimal 3 foto,
foto baru menggantikan foto lama di posisi yang sama) → editor dengan timer `EDIT_SECONDS` (pilih bingkai,
pilih foto per slot, geser posisi, balik horizontal/vertikal, zoom 100–300% per foto, filter; waktu habis =
otomatis disimpan) → upload foto berbingkai + semua foto asli → `POST /api/sessions` → layar hasil 60 detik:
QR ke `/s/{id}` + kode 6 angka (format "482 915") untuk mencari foto di domain publik.
Konstanta waktu ada di bagian atas `web/src/App.vue`.

## Kamera
- Pakai `navigator.mediaDevices.getUserMedia`, minta resolusi ideal 1920x1080.
- Sediakan pemilih kamera dari `enumerateDevices()`, dan simpan pilihan di localStorage.
  Sekarang dites dengan webcam laptop; nanti diganti kamera Pubdok yang dipasang sebagai webcam.
- Preview di-mirror dengan CSS `scaleX(-1)`. Foto hasil TIDAK di-mirror.

## Konvensi UI
- Semua teks yang terlihat tamu dalam Bahasa Indonesia.
- Ramah layar sentuh: tombol besar, minim teks, terbaca dari jarak 1–2 meter.
- Dipakai dalam mode kiosk fullscreen (`chrome --kiosk http://localhost:4000`).
- Tema Natal: merah, putih, hijau tua, emas. Tetap bersih dan tidak ramai.

## Jangan lakukan
- Jangan tambahkan upload cloud atau database. Autentikasi hanya kunci admin di atas (tanpa akun/user).
- Docker hanya untuk deploy ke VPS (`Dockerfile`, `docker-compose.yml`, `deploy/Caddyfile`). Cara laptop
  (`build.cmd` / `start.cmd`) tetap harus jalan tanpa Docker.
- Jangan tambahkan dependency baru tanpa menjelaskan alasannya terlebih dahulu.
- Jangan pakai UI framework berat (Vuetify, dsb.); cukup CSS biasa atau scoped CSS.
- Jangan ubah kontrak API dan model dua port di atas.

## Perintah
- Dev: `cd server && dotnet run`, lalu `cd web && npm run dev`, buka http://localhost:5173
- Build: `cd web && npm run build`, lalu `cd server && dotnet publish -c Release -o ../publish`
- VPS: `docker compose up -d --build` (data di volume `photobox-data` → `/data`). Panduan: `DEPLOY.md`.