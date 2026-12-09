# Deploy Photobox ke VPS (Docker)

Panduan menjalankan photobox di VPS sendiri. Kamera dan layar kiosk ada di **tablet atau laptop**;
VPS menjadi server (menyimpan foto, menyajikan aplikasi photobox dan halaman download tamu).

```
 Tablet / laptop (kiosk + kamera)                     VPS
 ┌───────────────────────────────┐  HTTPS   ┌─────────────────────────────────────┐
 │ https://admin.nhkbp-lontar... │ ───────▶ │ Caddy :443 ──▶ app:4000 (ADMIN)     │
 │ (masukkan kunci sekali)       │          │                 butuh ADMIN_SECRET  │
 └───────────────────────────────┘          │                                     │
 HP tamu (scan QR) ───────── HTTPS ───────▶ │ Caddy :443 ──▶ app:3000 (PUBLIK)    │
                                            │                 hanya /p /f /d /s   │
                                            └─────────────────────────────────────┘
```

- **Aplikasi photobox (admin)** dibuka di subdomain sendiri, mis. `https://admin.nhkbp-lontar.online`.
  Setiap perangkat harus memasukkan **kunci admin** (`ADMIN_SECRET`) sekali, lalu tetap masuk selama 30 hari.
- **Halaman download tamu** dibuka di domain utama, mis. `https://nhkbp-lontar.online/s/...`. Tanpa kunci.
- **HTTPS wajib** untuk admin: tanpa HTTPS, browser tablet memblokir kamera dan kunci terkirim tanpa enkripsi.
  Karena itu dibutuhkan domain; Caddy memasang sertifikat HTTPS gratis secara otomatis.

---

## 1. Siapkan VPS (sekali saja)

Contoh untuk Ubuntu/Debian. Login ke VPS lewat SSH, lalu:

```bash
# Pasang Docker + Docker Compose
curl -fsSL https://get.docker.com | sudo sh
sudo usermod -aG docker $USER
# Logout lalu login SSH lagi supaya grup docker aktif.

# Firewall: hanya SSH, HTTP, dan HTTPS yang dibuka.
sudo ufw allow OpenSSH
sudo ufw allow 80/tcp
sudo ufw allow 443/tcp
sudo ufw enable
```

> ⚠️ Port yang dibuka oleh Docker **melewati ufw**. Karena itu `docker-compose.yml` sengaja menulis
> `"127.0.0.1:4000:4000"`. **Jangan pernah** mengubahnya menjadi `"4000:4000"`: port admin akan terbuka
> lewat HTTP biasa, kunci bisa disadap, dan kamera tablet tetap tidak jalan.

**RAM:** proses build (Node + .NET SDK) butuh sekitar 1,5–2 GB. Kalau VPS hanya punya 1 GB, tambahkan swap dulu:

```bash
sudo fallocate -l 2G /swapfile && sudo chmod 600 /swapfile
sudo mkswap /swapfile && sudo swapon /swapfile
echo '/swapfile none swap sw 0 0' | sudo tee -a /etc/fstab
```

## 2. Domain (DNS)

Di pengelola domain, buat **dua DNS record A** yang mengarah ke IP VPS:

| Nama                                       | Tipe | Nilai  | Dipakai untuk                      |
| ------------------------------------------ | ---- | ------ | ---------------------------------- |
| `nhkbp-lontar.online` (atau `@`)           | A    | IP VPS | halaman download tamu              |
| `admin.nhkbp-lontar.online` (atau `admin`) | A    | IP VPS | aplikasi photobox di tablet/laptop |

Tunggu beberapa menit sampai DNS aktif (cek dengan `ping admin.nhkbp-lontar.online` dari laptop).

## 3. Ambil kode dan atur `.env`

```bash
git clone https://github.com/christianoSinaga/photobox-hkbp-lontar.git
cd photobox-hkbp-lontar
```

Buat kunci admin acak (simpan hasilnya di tempat aman, mis. password manager):

```bash
openssl rand -base64 24
```

Buat file `.env` di folder proyek (ganti nilai contoh dengan milikmu):

```bash
nano .env
```

Isi:

```
PHOTOBOX_SITE=nhkbp-lontar.online
PHOTOBOX_ADMIN_SITE=admin.nhkbp-lontar.online
ADMIN_SECRET=tempel-hasil-openssl-di-sini
```

Simpan (Ctrl+O, Enter, Ctrl+X), lalu batasi aksesnya: `chmod 600 .env`.
File `.env` tidak ikut ke GitHub (sudah ada di `.gitignore`). **Jangan bagikan isinya.**

> Kunci minimal 16 karakter. Jika lebih pendek, server menolak menyala dan menulis alasannya di log.

## 4. Jalankan

```bash
docker compose up -d --build
docker compose ps            # app dan caddy harus berstatus "running"
docker compose logs -f app   # harus ada baris "Port admin 4000 dikunci". Ctrl+C untuk keluar.
```

Cek dari laptop atau HP:

- `https://admin.nhkbp-lontar.online` → muncul halaman **"Masukkan kunci"**.
- `https://nhkbp-lontar.online/s/0000000000000000` → halaman kosong "not found" (normal; artinya terhubung).

Sertifikat HTTPS dibuat otomatis saat pertama kali dibuka (beberapa detik). Jika gagal, lihat
`docker compose logs caddy`; biasanya karena DNS belum mengarah ke VPS atau port 80/443 tertutup.

## 5. Masuk dari tablet (atau laptop)

1. Buka `https://admin.nhkbp-lontar.online` di Chrome (Android) atau Safari (iPad).
2. Masukkan **kunci admin**, tekan **Masuk**. Perangkat tetap masuk selama 30 hari.
3. Izinkan akses kamera.
4. Supaya layar penuh, pakai menu browser **Tambahkan ke Layar Utama**, lalu buka dari ikon tersebut.
   Di iPad, aplikasi dari Layar Utama mungkin meminta kunci sekali lagi.
5. Buka **Pengaturan Operator** (tahan judul 3 detik, atau Ctrl+Shift+S di laptop) dan isi **URL publik**
   dengan `https://nhkbp-lontar.online`.

**Mengunci perangkat lagi:** di Pengaturan Operator tekan **Keluar**.

**Mengganti kunci** (mis. kunci bocor): ubah `ADMIN_SECRET` di `.env`, lalu `docker compose up -d`.
Semua perangkat otomatis harus memasukkan kunci baru.

**Perlindungan:** setelah 10 kunci salah dalam 10 menit, login dikunci sementara untuk semua perangkat.
Tunggu beberapa menit, lalu coba lagi.

## 6. Memperbarui aplikasi

Setelah ada perubahan yang sudah di-push ke GitHub (termasuk template baru):

```bash
cd photobox-hkbp-lontar
git pull
docker compose up -d --build
```

Foto dan sesi tersimpan di volume Docker (`photobox-data`), jadi **tidak hilang** saat aplikasi diperbarui.
Perangkat yang sudah masuk tidak perlu memasukkan kunci lagi (kecuali `ADMIN_SECRET` diganti).

## 7. Backup foto

Di VPS:

```bash
cd ~/photobox-hkbp-lontar
docker compose cp app:/data ./backup-$(date +%F)
pwd && ls -d backup-*      # catat lokasi dan nama folder backup yang persis
```

Nama folder memakai **tanggal hari backup dibuat** (mis. `backup-2026-12-20`), bukan tanggal acara.

Lalu dari laptop, unduh foldernya. Pakai nama folder persis dari `ls` di atas, dan tulis path **tanpa `~/`**
(path tanpa `/` di depan otomatis dihitung dari home user di VPS; `~/` kadang tidak dikenali oleh `scp` Windows):

```bash
scp -r USER@IP-VPS:photobox-hkbp-lontar/backup-2026-12-20 .
```

Jika `pwd` menunjukkan lokasi lain (mis. `/root/photobox-hkbp-lontar`), pakai path lengkap itu, dan pastikan
`USER` sama dengan user yang menjalankan perintah backup.

Isi backup: `sessions/` (satu folder per tamu: `bingkai.jpg`, `foto-01.jpg`, ...), `photos/`
(foto yang belum masuk sesi), dan `data/config.json`.

## 8. (Opsional) Memindahkan data dari laptop ke VPS

```bash
# Dari laptop: kirim folder sessions ke VPS
scp -r server/sessions USER@IP-VPS:~/photobox-hkbp-lontar/import-sessions

# Di VPS: salin ke volume, betulkan pemilik file, lalu restart
cd photobox-hkbp-lontar
docker compose cp ./import-sessions/. app:/data/sessions/
docker compose exec -u root app chown -R app:app /data
docker compose restart app
```

## 9. Cadangan: akses admin lewat SSH tunnel

Jika domain admin bermasalah, laptop tetap bisa membuka photobox lewat SSH:

```bash
ssh -N -L 4000:localhost:4000 USER@IP-VPS
```

Biarkan jendela itu terbuka, lalu buka `http://localhost:4000` (atau double-click `start.cmd`).
Kunci admin tetap diminta. Pastikan server photobox lokal di laptop tidak sedang menyala.

## 9a. Halaman pencarian untuk tamu (domain utama)

`https://nhkbp-lontar.online` menampilkan halaman **"Cari fotomu"**. Tamu mengetik **kode foto 6 angka**
yang tampil di layar photobox (dan di halaman fotonya), lalu langsung dibawa ke halaman fotonya untuk melihat
dan mengunduh. Tidak ada daftar semua foto.

Supaya kode tidak bisa ditebak massal, setiap perangkat/IP hanya boleh salah memasukkan kode **10 kali per
10 menit** (lalu diminta menunggu). Tamu yang memasukkan kode dengan benar tidak terpengaruh.
Admin bisa mencari sesi berdasarkan kode di halaman Monitor.

Tombol **Edit Foto Sendiri** tetap hanya muncul jika admin menyalakan izinnya (lihat README bagian 6a).

## 10. Memantau foto dan penyimpanan

### Halaman Monitor (paling mudah)

Buka **`https://admin.nhkbp-lontar.online/monitor`** dari laptop atau HP mana pun (masukkan kunci admin
jika diminta). Halaman ini diperbarui otomatis setiap 5 detik:

- **Ringkasan:** jumlah tamu (total dan hari ini), jumlah dan ukuran foto, **sisa disk** dengan perkiraan
  "±N tamu lagi", waktu sesi terakhir, dan jumlah foto lepas.
- **Galeri live:** sesi terbaru muncul sendiri dengan tanda **Baru**.
- **Download ke laptop:** per foto, **ZIP satu sesi**, atau centang beberapa sesi lalu **Download ZIP**.
- **Hapus:** satu foto, satu sesi, atau beberapa sesi sekaligus (selalu ada konfirmasi; **hapus = permanen**).
  Tombol **Bersihkan** menghapus foto lepas (ter-upload tapi sesinya tidak jadi) yang berumur > 15 menit.
- Klik foto sesi untuk melihat semua fotonya dan menyalakan/mematikan izin edit tamu.

### Lewat terminal VPS

Satu perintah untuk melihat semuanya (jalankan di VPS, dari folder proyek):

```bash
bash deploy/cek-penyimpanan.sh
```

Contoh hasil:

```
== Disk VPS ==
Filesystem      Size  Used Avail Use% Mounted on
/dev/vda1        20G  7.1G   12G  38% /

== Docker (image, cache build, volume) ==
TYPE            TOTAL     ACTIVE    SIZE      RECLAIMABLE
Images          4         2         1.6GB     1.1GB (68%)
Build Cache     35        0         820MB     820MB
Local Volumes   3         3         412MB     0B (0%)

== Foto photobox (volume photobox-data) ==
398M    sessions
1.2M    photos
Jumlah sesi (tamu): 87
Rata-rata per sesi: 4.5 MB
```

Cara membaca:
- **Avail / Use%** di bagian *Disk VPS*: sisa ruang. Skrip memberi peringatan mulai 80%.
- **RECLAIMABLE** di bagian *Docker*: ruang yang bisa dikosongkan tanpa menghapus foto.
- **sessions**: total foto tamu. **Rata-rata per sesi** × jumlah tamu yang diharapkan = kebutuhan ruang.

**Mengosongkan ruang** (foto di volume `photobox-data` TIDAK ikut terhapus):

```bash
docker image prune -f      # image lama sisa build sebelumnya
docker builder prune -f    # cache build
```

Jangan pernah menjalankan `docker volume prune` atau `docker compose down -v`, karena itu **menghapus semua foto**.

Perintah satuan jika ingin mengecek manual:

| Yang dicek | Perintah |
|---|---|
| Sisa disk VPS | `df -h /` |
| Pemakaian Docker | `docker system df` |
| Ukuran foto | `docker compose exec app du -sh /data/sessions` |
| RAM dan CPU container (live) | `docker stats` (Ctrl+C untuk keluar) |
| RAM VPS | `free -h` |

## Perintah yang sering dipakai

| Keperluan               | Perintah (di folder proyek di VPS)                |
| ----------------------- | ------------------------------------------------- |
| Lihat status            | `docker compose ps`                               |
| Lihat log server        | `docker compose logs -f app`                      |
| Lihat log Caddy (HTTPS) | `docker compose logs -f caddy`                    |
| Restart                 | `docker compose restart`                          |
| Matikan                 | `docker compose down` (data tetap aman di volume) |

## Batasan

- **Kamera tablet:** hanya kamera yang terbaca oleh browser tablet. Kamera DSLR harus mendukung mode webcam USB (UVC)
  dan tabletnya harus bisa membacanya. Wajib dites sebelum hari-H.
- **Internet:** semua foto dikirim dari tablet/laptop ke VPS (sekitar 3–6 MB per tamu), jadi koneksi di lokasi acara
  harus stabil. Kalau upload gagal, tombol **Coba Lagi** melanjutkan dari foto yang belum terkirim.
