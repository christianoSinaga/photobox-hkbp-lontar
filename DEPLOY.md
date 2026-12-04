# Deploy Photobox ke VPS (Docker)

Panduan menjalankan photobox di VPS sendiri, bukan di laptop. Kamera dan layar kiosk tetap di laptop;
VPS hanya menjadi server (menyimpan foto dan menyajikan halaman download tamu).

```
 Laptop (kiosk + kamera)                         VPS
 ┌──────────────────────┐   SSH tunnel    ┌──────────────────────────────┐
 │ Chrome localhost:4000 │ ──────────────▶ │ 127.0.0.1:4000  app (ADMIN)  │
 └──────────────────────┘                 │                               │
                                           │ :80 / :443  Caddy ──▶ app:3000 │ ◀── HP tamu (scan QR)
                                           └──────────────────────────────┘
```

- **Port 4000 (admin, tanpa login)** hanya terbuka untuk VPS itu sendiri. Laptop mengaksesnya lewat
  **SSH tunnel**, jadi tidak ada orang lain di internet yang bisa membukanya.
- **Port 3000 (publik)** dibuka ke internet oleh **Caddy** di port 80/443, dengan HTTPS otomatis jika memakai domain.
  Server photobox sendiri tetap menolak semua path selain `/p`, `/f`, `/d`, `/s`.
- Tidak perlu VS Code Ports / Dev Tunnels lagi, dan tamu tidak melihat halaman peringatan "developer tunnel".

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
> `"127.0.0.1:4000:4000"`. **Jangan pernah** mengubahnya menjadi `"4000:4000"`.

**RAM:** proses build (Node + .NET SDK) butuh sekitar 1,5–2 GB. Kalau VPS hanya punya 1 GB, tambahkan swap dulu:

```bash
sudo fallocate -l 2G /swapfile && sudo chmod 600 /swapfile
sudo mkswap /swapfile && sudo swapon /swapfile
echo '/swapfile none swap sw 0 0' | sudo tee -a /etc/fstab
```

## 2. (Opsional) Domain

Kalau punya domain, buat **DNS record A** yang mengarah ke IP VPS, misalnya `foto.contoh.com → 203.0.113.10`.
Dengan domain, halaman download memakai HTTPS otomatis. Tanpa domain, tamu membuka `http://IP-VPS/...`.

## 3. Ambil kode dan jalankan

```bash
git clone https://github.com/christianoSinaga/photobox-hkbp-lontar.git
cd photobox-hkbp-lontar
```

Jika memakai domain, buat file `.env` berisi domain tersebut (lewati langkah ini jika tanpa domain):

```bash
echo "PHOTOBOX_SITE=foto.contoh.com" > .env
```

Build dan jalankan:

```bash
docker compose up -d --build
docker compose ps            # app dan caddy harus berstatus "running"
docker compose logs -f app   # Ctrl+C untuk keluar dari log
```

**Cek halaman publik** dari laptop atau HP: buka `http://IP-VPS/s/0000000000000000` (atau `https://domainmu/...`).
Halaman "not found" kosong berarti Caddy dan server sudah tersambung. Membuka `http://IP-VPS/` juga harus 404,
karena aplikasi admin tidak boleh terlihat dari internet.

## 4. Membuka photobox dari laptop (SSH tunnel)

Di laptop (PowerShell, Command Prompt, atau Git Bash), jalankan dan **biarkan jendelanya terbuka** selama acara:

```bash
ssh -N -L 4000:localhost:4000 USER@IP-VPS
```

Lalu:
- **Tes biasa:** buka `http://localhost:4000` di Chrome.
- **Mode kiosk:** double-click **`start.cmd`**. Skrip mendeteksi server sudah menyala (lewat tunnel)
  dan langsung membuka Chrome kiosk.

> Pastikan server photobox **lokal** di laptop (`dotnet run` atau jendela server lama) **tidak** sedang menyala,
> karena port 4000 laptop dipakai oleh tunnel.

Kamera tetap bisa dipakai karena browser membuka alamat `localhost`.

## 5. Atur URL publik

Di photobox, buka **Pengaturan Operator** (Ctrl+Shift+S), lalu isi **URL publik** dengan:
- `https://foto.contoh.com` jika memakai domain, atau
- `http://IP-VPS` jika tanpa domain.

Simpan. QR tamu sekarang mengarah langsung ke VPS.

## 6. Memperbarui aplikasi

Setelah ada perubahan yang sudah di-push ke GitHub (termasuk template baru):

```bash
cd photobox-hkbp-lontar
git pull
docker compose up -d --build
```

Foto dan sesi tersimpan di volume Docker (`photobox-data`), jadi **tidak hilang** saat aplikasi diperbarui.

## 7. Backup foto

Di VPS:

```bash
cd photobox-hkbp-lontar
docker compose cp app:/data ./backup-$(date +%F)
```

Lalu dari laptop, unduh foldernya:

```bash
scp -r USER@IP-VPS:~/photobox-hkbp-lontar/backup-2026-12-19 .
```

Isi backup: `sessions/` (satu folder per tamu: `bingkai.jpg`, `foto-01.jpg`, ...), `photos/`
(foto yang belum masuk sesi), dan `data/config.json`.

## 8. (Opsional) Memindahkan data dari laptop ke VPS

Kalau sudah ada sesi foto di laptop yang ingin ikut dipindahkan:

```bash
# Dari laptop: kirim folder sessions ke VPS
scp -r server/sessions USER@IP-VPS:~/photobox-hkbp-lontar/import-sessions

# Di VPS: salin ke volume, betulkan pemilik file, lalu restart
cd photobox-hkbp-lontar
docker compose cp ./import-sessions/. app:/data/sessions/
docker compose exec -u root app chown -R app:app /data
docker compose restart app
```

## Perintah yang sering dipakai

| Keperluan | Perintah (di folder proyek di VPS) |
|---|---|
| Lihat status | `docker compose ps` |
| Lihat log server | `docker compose logs -f app` |
| Lihat log Caddy (HTTPS) | `docker compose logs -f caddy` |
| Restart | `docker compose restart` |
| Matikan | `docker compose down` (data tetap aman di volume) |

## Batasan

- **Tablet:** tablet tidak bisa membuat SSH tunnel semudah laptop. Untuk sekarang, kiosk dijalankan dari laptop.
- **Internet:** semua foto dikirim dari laptop ke VPS (sekitar 3–6 MB per tamu), jadi koneksi di lokasi acara harus stabil.
  Kalau upload gagal, tombol **Coba Lagi** melanjutkan dari foto yang belum terkirim.
