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
  GET aset editor tamu di `/g/...` (tanpa `..`), dan POST `/e/{id}/bingkai`. Aplikasi admin dan `/api` tetap 404.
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
- `POST /api/sessions`: body `{ "main": string, "photos": string[], "instagram": string | null }` berisi id foto
  yang sudah di-upload (`main` = foto berbingkai, `photos` = semua foto asli sesi itu) dan username Instagram tamu
  (boleh dengan/tanpa "@"; null jika tidak diisi; jika diisi tapi tidak valid = 400).
  Respons: `{ "id": string, "url": string | null }`; `url` mengarah ke `/s/{id}`, atau null jika URL publik belum diatur.
- `GET /api/sessions?limit=&q=`: daftar sesi terbaru (id, main, photoCount, createdAt, editAllowed, editsUsed, instagram),
  untuk galeri operator. `q` menyaring username yang mengandung teks itu; `q=-` = hanya sesi tanpa username.
- `PUT /api/sessions/{id}/edit`: body `{ "allowed": bool }`. Izinkan/cabut izin tamu mengedit sendiri.
  Respons `{ "editAllowed", "editsUsed", "maxEdits" }`. Menyalakan izin lagi mengulang jatah ke 0.

Monitor admin (halaman `GET /monitor` = `wwwroot/monitor.html`, sumber `web/monitor.html` + `web/src/monitor/`):
- `GET /api/stats`: `{ sessions, sessionsToday, photos, photoBytes, loosePhotos, loosePhotoBytes,
  diskTotalBytes, diskFreeBytes, lastSessionAt }` (di-cache 5 detik).
- `GET /api/sessions/{id}`: detail `{ id, createdAt, folder, main, photos, previousMains, editAllowed, editsUsed }`.
- `GET /api/sessions/{id}/zip` dan `GET /api/sessions/zip?ids=a,b,c`: ZIP streaming (tanpa buffer di RAM/disk).
- `DELETE /api/sessions/{id}`: hapus permanen satu sesi.
- `DELETE /api/photos/{id}`: hapus permanen satu foto (foto lepas, foto asli, atau versi lama); foto berbingkai
  utama sesi ditolak 409 (hapus sesinya saja).
- `DELETE /api/photos/loose`: hapus foto lepas yang berumur > 15 menit. Respons `{ deleted }`.

Publik (port 3000):
- `GET /` dan `GET /cari?u={username}`: halaman utama domain tamu = pencarian sesi berdasarkan username Instagram.
  Hanya hasil yang **cocok persis** (tanpa membedakan huruf besar/kecil, "@" boleh diketik) yang ditampilkan,
  berisi foto berbingkai, tanggal, dan link ke `/s/{id}`. Tidak ada daftar semua sesi.
- `GET /p/{id}`: halaman HTML mobile-friendly berisi foto, tombol "Download Foto",
  dan petunjuk untuk iPhone (tekan lama lalu Simpan ke Foto).
- `GET /f/{id}`: file JPEG inline.
- `GET /d/{id}`: file JPEG sebagai attachment, nama file `natal-naposo-{id}.jpg`.
- `GET /s/{id}`: halaman sesi berisi foto berbingkai + tombol "Download Foto", tombol "Edit Foto Sendiri"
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
  `server/sessions/@{instagram}_{yyyy-MM-dd_HH-mm-ss}/` (tanpa username: `tanpa-ig_{yyyy-MM-dd_HH-mm-ss}/`,
  jika bentrok diberi akhiran `-2`, `-3`, ...) berisi `bingkai.jpg`, `foto-01.jpg`, `foto-02.jpg`, ... dan
  `session.json` (id sesi, username, pemetaan id foto ke nama file). Logika ini ada di `server/PhotoStore.cs`.
  Folder format lama `{yyyy-MM-dd_HH-mm-ss}_{sessionId}/` tetap dibaca. Indeks memakai id di `session.json`.
- Username Instagram disimpan tanpa "@" dan huruf kecil; valid = huruf, angka, titik, garis bawah, maks 30,
  tidak diawali/diakhiri titik, tanpa titik ganda (`InstagramHandle` di `PhotoStore.cs`, `isValidInstagram` di web).
- URL publik tetap memakai id foto; lokasi file dicari lewat indeks di memori yang dibangun saat server menyala.
  Foto yang sudah masuk sesi tidak boleh dipakai di sesi lain.
- Id sesi memakai format dan validasi yang sama dengan id foto. Isi `session.json` divalidasi ulang saat dibaca:
  semua id lolos regex dan nama file harus `bingkai.jpg`, `bingkai-edit-NN.jpg`, atau `foto-NN.jpg` (tidak bisa keluar folder).
- Hasil edit tamu disimpan sebagai `bingkai-edit-NN.jpg` dan menjadi `main`; versi sebelumnya masuk `previousMains`.
  `bingkai.jpg` asli dari kiosk tidak pernah ditimpa. `session.json` ditulis lewat file sementara (atomik).
- Sesi format lama (`server/sessions/{id}.json` + foto di `server/photos/`) dipindahkan otomatis ke format folder
  saat server menyala.
- Halaman publik yang menampilkan lebih dari satu foto hanya `/s/{id}` (foto dari sesi itu saja) dan hasil
  pencarian `/cari` (hanya sesi milik username yang dicari, cocok persis). Tidak ada halaman publik yang
  menampilkan daftar semua foto atau semua sesi, dan pencarian sebagian nama tidak tersedia untuk publik.

## Format template
Template ada di `web/public/templates/`. Setiap template terdiri dari PNG frame dengan
lubang transparan dan file JSON:
```json
{ "id": "natal-2x3", "name": "Natal Naposo 2x3", "frame": "/templates/natal-2x3.png",
  "width": 1200, "height": 1800,
  "slots": [{ "x": 40, "y": 80, "w": 540, "h": 400 }] }
```
Daftar template dibaca dari `web/public/templates/index.json` (array berisi path file JSON).
Foto digambar dengan crop cover (default di tengah; tamu bisa menggeser posisi crop di editor).
Filter opsional hanya mengenai foto, lalu PNG frame digambar di atasnya. Hasil akhir berupa JPEG kualitas 0.92.

## Alur sesi
Beranda (preview template, tombol Mulai) → tutorial bersiap 15 detik (bisa dilewati) →
8 foto dengan hitung mundur 5 detik per foto → pilih retake (timer 20 detik; sekali, maksimal 3 foto,
foto baru menggantikan foto lama di posisi yang sama) → editor dengan timer `EDIT_SECONDS` (pilih bingkai,
pilih foto per slot, geser posisi, balik horizontal/vertikal, zoom 100–300% per foto, filter; waktu habis =
otomatis lanjut) → layar username Instagram (wajib; keyboard di layar `HandleKeyboard.vue`; timer 45 detik,
waktu habis = disimpan tanpa username jika belum valid) → upload foto berbingkai + 8 foto asli →
`POST /api/sessions` → QR ke `/s/{id}` + petunjuk mencari @username di domain publik (layar hasil 60 detik).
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