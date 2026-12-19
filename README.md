# Photobox Natal Remaja Naposo HKBP Lontar 2026

Panduan untuk operator photobox. Tidak perlu bisa memprogram, cukup ikuti langkah-langkahnya.

## Cara kerja singkat

1. Tamu melihat pilihan bingkai di layar awal, lalu menekan **Mulai Foto**.
2. Tamu memilih **mau foto berapa kali** (maksimal 8). Hanya jumlah yang punya bingkai yang cocok yang ditampilkan;
   bingkai yang kotaknya lebih banyak dari jumlah foto tidak ditawarkan.
3. Muncul petunjuk bersiap selama 15 detik (bisa dilewati dengan tombol **Saya Siap!**).
4. Diambil foto sebanyak pilihan tadi, masing-masing dengan hitungan mundur 5 detik.
5. Tamu boleh **mengulang maksimal 3 foto** (sekali saja). Ada waktu 20 detik untuk memilih.
6. Tamu mengedit selama **40 detik**: memilih bingkai, memilih foto untuk tiap kotak, menggeser,
   membalik, memperbesar/memperkecil foto, dan memilih filter. Waktu habis = hasil otomatis disimpan.
7. Foto berbingkai dan semua foto asli disimpan dalam **satu folder per tamu**.
8. Di layar muncul **kode QR** dan **kode foto 6 angka** (mis. `482 915`). Tamu memindai QR dengan HP
   untuk mendownload foto berbingkai dan semua foto aslinya. Kode 6 angka juga tampil di halaman fotonya.
   Kapan saja, tamu bisa membuka **nhkbp-lontar.online** dan mengetik kode itu untuk menemukan fotonya lagi.

Supaya HP tamu bisa membuka foto dari laptop ini, kita memakai fitur **Ports** di VS Code
yang membuat alamat internet sementara. Karena itu **laptop harus tersambung ke internet**
dan **VS Code harus tetap terbuka** selama acara.

---

## 1. Persiapan (cukup sekali)

Pastikan program berikut sudah terpasang di laptop:

- **Google Chrome**
- **Visual Studio Code** dan sudah **login dengan akun GitHub** (ikon orang di pojok kiri bawah VS Code)
- **.NET SDK** dan **Node.js** (biasanya sudah dipasang oleh tim teknis)

Lalu buat versi siap pakai aplikasinya:

1. Buka folder proyek ini di File Explorer.
2. Double-click **`build.cmd`**.
3. Tunggu sampai muncul tulisan hijau **"Build selesai"**, lalu tekan Enter.

Ulangi langkah ini setiap kali ada perubahan aplikasi atau template baru.

> Jangan double-click file `.ps1` secara langsung. Windows memblokirnya, sehingga jendela hanya muncul sekelebat lalu menutup. Selalu pakai file `.cmd`.

---

## 2. Menyalakan photobox (hari-H)

Ikuti urutannya:

1. Colokkan charger laptop dan kamera.
2. Buka **VS Code**, lalu buka folder proyek ini (**File → Open Folder**).
3. Double-click **`start.cmd`**.
   - Sebuah jendela biru (PowerShell) akan terbuka. **Ini adalah server, jangan ditutup selama acara.**
   - Chrome akan terbuka layar penuh (mode kiosk) dan menampilkan layar sambutan photobox.
4. Lakukan **forward port 3000** (bagian 3) dan **tempel URL-nya ke pengaturan** (bagian 4).
5. Coba berfoto sekali dan pindai QR-nya dengan HP (lihat checklist di bawah).

---

## 3. Forward port 3000 dan ubah ke Public

Langkah ini dilakukan di **VS Code**:

1. Buka tab **Ports**. Jika tidak terlihat: menu **View → Open View… → ketik "Ports"**.
   (Biasanya ada di panel bawah, di sebelah tab *Terminal*.)
2. Klik **Forward a Port**, ketik **`3000`**, tekan Enter.
3. Pada baris port 3000, **klik kanan → Port Visibility → Public**.
   Kolom *Visibility* harus bertuliskan **Public**. Kalau masih *Private*, HP tamu tidak bisa membuka foto.
4. Pada kolom **Forwarded Address**, klik kanan → **Copy Local Address** (atau klik ikon salin).
   Alamatnya mirip seperti `https://abcd1234-3000.asse.devtunnels.ms`.

> ⚠️ **Port 3000 = Public (untuk tamu). Port 4000 = ruang kendali operator.**
> Port 4000 hanya boleh di-forward sebagai **Private** (lihat bagian 3a), **tidak pernah Public**.
> Kalau port 4000 Public, siapa pun yang tahu alamatnya bisa melihat semua foto tamu dan mengganti link QR.

---

## 3a. Memakai tablet sebagai layar photobox (opsional)

Kalau photobox dijalankan di tablet (bukan di laptop), laptop tetap menjadi server.

**Di laptop (VS Code):**
1. Di tab **Ports**, klik **Forward a Port**, ketik **`4000`**, tekan Enter.
2. Pastikan kolom *Visibility* untuk port 4000 bertuliskan **Private**. Jangan diubah ke Public.
3. Salin alamat port 4000, misalnya `https://abcd1234-4000.asse.devtunnels.ms`.
   Kirim alamat ini ke tablet, misalnya lewat chat ke diri sendiri.

**Di tablet:**
1. Buka alamat port 4000 di **Chrome** (Android) atau **Safari** (iPad).
2. Akan muncul halaman login. Masuk dengan **akun GitHub yang sama** dengan yang dipakai di VS Code.
3. Izinkan akses kamera saat diminta.
4. Supaya tampil layar penuh tanpa address bar, pakai menu browser **Tambahkan ke Layar Utama**
   (*Add to Home Screen*), lalu buka photobox dari ikon tersebut.
   Selain itu, aplikasi juga otomatis masuk layar penuh saat tamu menekan **Mulai Foto**.
5. Di pengaturan tablet, atur layar **tidak pernah mati** dan matikan rotasi otomatis bila perlu.
   (Aplikasi juga berusaha menjaga layar tetap menyala, tapi tidak semua tablet mendukung.)

**Kamera di tablet:** aplikasi hanya bisa memakai kamera yang terbaca oleh browser tablet.
Kamera DSLR harus mendukung mode **webcam USB (UVC)** dan tablet harus bisa membacanya.
**Wajib dites sebelum hari-H.** Kalau DSLR tidak muncul di pilihan kamera, pakai kamera bawaan tablet,
atau jalankan photobox di laptop seperti biasa.

**Internet:** semua foto dikirim dari tablet ke laptop lewat internet (sekitar 3–6 MB per tamu).
Pastikan sinyal di lokasi cukup kuat.

---

## 4. Menempel URL di pengaturan

1. Buka **Pengaturan Operator**:
   - di laptop: tekan **Ctrl + Shift + S**;
   - di tablet: **tahan tulisan judul** di layar awal selama **3 detik**.

   Tamu tidak bisa melihat tombolnya.
2. Pada bagian **URL publik**, tempel alamat dari langkah 3 ke kotak isian, lalu tekan **Simpan**.
3. Pastikan tulisan **Aktif:** sekarang menampilkan alamat tersebut.
4. Tekan **Tutup** atau tombol **Esc**.

Alamat ini tersimpan otomatis. Tapi kalau VS Code memberi alamat baru (misalnya setelah laptop
restart), tempel ulang alamat yang baru.

---

## 5. Mengganti kamera

1. Colokkan kamera baru (misalnya kamera Pubdok).
2. Buka **Pengaturan Operator** (Ctrl + Shift + S, atau tahan judul 3 detik di tablet).
3. Pada bagian **Kamera**, pilih kamera yang diinginkan dari daftar.
4. Kalau gambar tidak muncul, tekan **Muat Ulang Kamera**.

Pilihan kamera diingat. Kalau kamera pilihan tercabut lalu dicolok lagi, photobox akan
otomatis kembali memakainya.

---

## 6. Tamu terlambat memindai QR

1. Buka **Pengaturan Operator** (Ctrl + Shift + S, atau tahan judul 3 detik di tablet).
2. Di bagian **Galeri sesi**, sentuh foto tamu tersebut (urutan terbaru di atas).
3. Kode QR sesinya akan tampil lagi. Minta tamu memindainya.

---

## 6b. Memantau, mengunduh, dan menghapus foto

Buka halaman **Monitor** di browser lain (bukan di layar kiosk):
- di laptop server: `http://localhost:4000/monitor`
- di VPS: `https://admin.nhkbp-lontar.online/monitor` (lihat DEPLOY.md)

Di sana terlihat jumlah tamu, sisa disk, dan semua sesi foto secara live. Foto bisa diunduh satu per satu
atau sebagai ZIP, dan bisa dihapus (permanen, selalu ada konfirmasi).

---

## 6a. Tamu ingin mengedit fotonya sendiri di HP

Secara default tamu hanya bisa melihat dan mengunduh. Jika tamu meminta:

1. Buka **Pengaturan Operator** → **Galeri sesi**, lalu sentuh foto tamu tersebut.
2. Nyalakan **"Izinkan tamu mengedit sendiri"**. Di galeri, sesi itu ditandai **Edit aktif**.
3. Minta tamu membuka lagi link fotonya (atau scan ulang QR). Akan muncul tombol **Edit Foto Sendiri**.
   Tamu bisa memilih bingkai, foto, posisi, dan filter, lalu menyimpan.

Ketentuan:
- Tamu boleh menyimpan hasil edit **maksimal 5 kali**. Setelah itu izin otomatis mati.
  Nyalakan lagi jika tamu masih ingin mengedit (jatahnya kembali 5).
- Foto asli dari photobox **tidak pernah hilang**: tetap ada di bagian **Versi sebelumnya** di halaman tamu,
  dan di folder sesinya sebagai `bingkai.jpg` (hasil edit disimpan sebagai `bingkai-edit-01.jpg`, dst.).
- Matikan saklar kapan saja untuk mencabut izin.

---

## 7. Menambah template (bingkai) baru

### Cara termudah: halaman Desain Bingkai (tanpa build ulang)

Buka **`http://localhost:4000/designer`** (atau tombol **Desain Bingkai** di halaman Monitor).

1. Di Canva, tandai setiap tempat foto dengan **kotak hitam pekat** (`#000000`), maksimal 8 kotak, lalu unduh sebagai **PNG**.
   Ukuran yang disarankan: 1200 × 1800 (grid) atau 600 × 1800 (strip). Kotak berasio 16:9 paling pas dengan foto kamera.
2. Klik **Bingkai baru** dan pilih PNG tersebut, lalu pilih:
   - **Otomatis**: sistem mencari kotak hitam dan menjadikannya lubang foto transparan.
   - **Atur sendiri**: atur lubang foto dengan alat seperti Photoshop. Alatnya: Pilih & pindah (V), Kotak (M),
     Tongkat ajaib (W, klik kotak hitam), Tangan (H / tahan Spasi), dan Zoom (Z / Ctrl+scroll). Tersedia juga snap,
     kunci rasio, Undo (Ctrl+Z), dan isian angka X/Y/Lebar/Tinggi.
3. Lihat hasilnya dengan **Preview foto**. Isi lubang dengan foto dari sesi yang sudah ada (**Pilih dari sesi**)
   atau foto dari komputer.
4. **Simpan**. Bingkai yang dicentang **Tampil di photobox** muncul di beranda photobox setelah sesi berikutnya selesai
   (atau setelah halaman dimuat ulang), dan juga di editor tamu.

Bingkai ini disimpan server di folder `server/templates/` (di VPS: volume `/data/templates`), bukan di `web/public`.

### Cara manual (bingkai bawaan, ikut build)

Setiap template terdiri dari **dua file** di folder `web/public/templates/`:

1. **Gambar bingkai PNG.** Bagian tempat foto harus **transparan (bolong)**.
   Ukuran gambar harus sama persis dengan `width` × `height` di file JSON.

   > Jika tim desain menandai lubang foto dengan **kotak hitam** (bukan transparan), jalankan:
   > `powershell -ExecutionPolicy Bypass -File tools\lubang-hitam-ke-transparan.ps1 -InputPath web\public\templates\nama.png -OutputPath web\public\templates\nama.png`
   > Kotak hitam besar diubah menjadi transparan dan koordinat `slots` langsung dicetak (tinggal disalin ke JSON).
   > Simpan dulu file aslinya (contoh: `tools\template-originals\`).
2. **File JSON**, contohnya `natal-baru.json`:

   ```json
   {
     "id": "natal-baru",
     "name": "Natal Naposo Baru",
     "frame": "/templates/natal-baru.png",
     "width": 1200,
     "height": 1800,
     "slots": [
       { "x": 40, "y": 80, "w": 540, "h": 400 },
       { "x": 620, "y": 80, "w": 540, "h": 400 }
     ]
   }
   ```

   - `slots` adalah daftar lubang foto. `x`, `y` = posisi pojok kiri atas, `w`, `h` = lebar dan tinggi (dalam piksel).
   - Jumlah `slots` maksimal 8, karena satu sesi mengambil maksimal 8 foto.
   - `group` (opsional) = id desain asal. Isi sama untuk varian satu desain (mis. versi 6 foto dan 2 foto),
     supaya beranda hanya menampilkan satu kartu per desain dan editor memilih varian yang sesuai jumlah foto.
   - Minta tim desain mencatat koordinat lubang-lubang ini.

Lalu:

3. Tambahkan nama file JSON ke `web/public/templates/index.json`, contoh:
   ```json
   ["/templates/natal-2x3.json", "/templates/natal-strip-4.json", "/templates/natal-baru.json"]
   ```
4. **Cek koordinatnya** (butuh bantuan tim teknis): jalankan mode development
   (`cd web` lalu `npm run dev`), buka `http://localhost:5173/template-preview.html`.
   Kotak berwarna harus pas dengan lubang bingkai, dan halaman itu harus menampilkan
   "✓ Semua pengecekan lolos".
5. Jalankan ulang **`build.cmd`**, lalu **`start.cmd`**.

---

## 8. Keluar dari mode kiosk

- Tekan **Alt + F4** untuk menutup Chrome mode kiosk.
- Server tetap menyala di jendela PowerShell. Untuk membuka photobox lagi, jalankan **`start.cmd`**
  sekali lagi. Skrip akan mendeteksi server yang sudah menyala dan hanya membuka Chrome.

**Mematikan photobox sepenuhnya** (setelah acara):

1. Tekan **Alt + F4** untuk menutup Chrome.
2. Di jendela PowerShell server, tekan **Ctrl + C** atau tutup jendelanya.

---

## 9. Kalau ada masalah

| Masalah | Solusi |
|---|---|
| Layar menampilkan "Kamera tidak terdeteksi" | Periksa kabel kamera, lalu sentuh **Coba Lagi**. Cek pilihan kamera di Ctrl+Shift+S. |
| "Kamera sedang dipakai aplikasi lain" | Tutup Zoom, Teams, OBS, atau aplikasi kamera lain, lalu **Coba Lagi**. |
| "Izin kamera ditolak" | Tutup Chrome (Alt+F4) dan jalankan ulang `start.cmd`. |
| Ada pita merah "Server belum tersambung" | Jendela PowerShell server tertutup. Jalankan ulang `start.cmd`. |
| "Foto gagal disimpan" | Pastikan server menyala, lalu sentuh **Coba Lagi**. Foto tidak hilang selama tombol Coba Lagi masih ada. |
| Layar hasil bertuliskan "Link download belum tersedia" | URL publik belum diatur (bagian 3 dan 4). Fotonya sudah aman. Tampilkan ulang QR lewat galeri (bagian 6). |
| HP tamu tidak bisa membuka link | Periksa port 3000 masih **Public** di VS Code, VS Code masih terbuka, dan internet laptop menyala. |
| HP tamu menampilkan halaman peringatan "developer tunnel" | Itu normal dari VS Code. Minta tamu menekan **Continue**. |
| Aplikasi menampilkan "Terjadi kesalahan" | Sentuh **Muat Ulang**. |

Foto setiap tamu tersimpan di folder sendiri di dalam **`server/sessions`**, dinamai kode foto, tanggal,
dan jam, misalnya `482915_2026-12-19_19-05-33`. Isinya `bingkai.jpg` (foto berbingkai),
`foto-01.jpg` sampai `foto-08.jpg` (foto asli), dan `session.json` (jangan dihapus atau diubah).
Folder **`server/photos`** hanya berisi foto yang belum selesai disimpan (misalnya tamu membatalkan di tengah jalan).
Salin kedua folder ini ke flashdisk setelah acara sebagai cadangan.

---

## ✅ Checklist sebelum acara

**H-1 (sehari sebelumnya)**
- [ ] `build.cmd` sudah dijalankan dan berhasil.
- [ ] Kamera yang akan dipakai sudah dicoba dan dipilih lewat Ctrl+Shift+S.
- [ ] Template bingkai yang dipakai sudah benar dan terlihat bagus di hasil foto.
- [ ] Sudah tes lengkap: foto → scan QR dengan **HP Android dan iPhone** → foto bisa didownload.

**Hari-H, sebelum tamu datang**
- [ ] Charger laptop tercolok. Mode *sleep* laptop dimatikan
      (Settings → System → Power → Screen and sleep → **Never**).
- [ ] Laptop tersambung ke internet (Wi-Fi gereja atau hotspot).
- [ ] VS Code terbuka dan login GitHub.
- [ ] `start.cmd` sudah dijalankan. Jendela PowerShell server terbuka dan tidak ditutup.
- [ ] Port 3000 sudah di-forward dan **Public**.
- [ ] URL publik sudah ditempel di Ctrl+Shift+S, dan tulisan **Aktif** menampilkan alamat yang benar.
- [ ] Jika memakai tablet: port 4000 di-forward sebagai **Private** (bukan Public), tablet sudah login GitHub,
      kamera DSLR terbaca di pilihan kamera, dan layar tablet diatur tidak pernah mati.
- [ ] Tes satu foto dan pindai QR-nya dengan HP. Fotonya terbuka dan bisa didownload.
- [ ] Notifikasi Windows dimatikan (Focus Assist / Do not disturb) agar tidak muncul di layar.
- [ ] Pencahayaan di area foto cukup terang.

**Setelah acara**
- [ ] Salin folder `server/photos` dan `server/sessions` ke flashdisk/cadangan.
- [ ] Biarkan server dan port tetap menyala beberapa hari jika tamu masih perlu mendownload,
      atau umumkan batas waktu download.
