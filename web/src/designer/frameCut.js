/**
 * Pengolahan PNG bingkai untuk halaman designer.
 *
 * Desain dari Canva tidak bisa diekspor dengan lubang transparan (tanpa Pro), jadi lubang foto ditandai
 * KOTAK HITAM PEKAT. Di sini kotak hitam itu dicari (deteksi otomatis / tongkat ajaib) lalu dijadikan transparan.
 *
 * Setiap slot punya `cut`:
 * - "dark": hanya piksel hitam (atau yang sudah transparan) di dalam kotak slot yang dijadikan transparan.
 *   Tepi anti-alias (abu-abu, campuran hitam dan warna bingkai) dibuat semi-transparan supaya tidak ada garis gelap.
 *   Bentuk lubang mengikuti bentuk hitamnya (boleh bulat/tidak kotak).
 * - "rect": seluruh kotak slot dikosongkan (opsional dengan sudut membulat).
 */

/** Piksel dianggap hitam jika R, G, dan B semuanya <= nilai ini. */
export const DARK_MAX = 40
/** Area hitam/transparan lebih kecil dari ini (bagian dari luas gambar) bukan lubang foto (mis. tulisan hitam). */
export const MIN_HOLE_FRACTION = 0.005
export const MAX_SLOTS = 8

/** Rasio foto kamera (1920x1080). Slot dengan rasio ini tidak memotong foto. */
export const CAMERA_RATIO = 16 / 9

export function imageToCanvas(img) {
  const c = document.createElement('canvas')
  c.width = img.naturalWidth ?? img.width
  c.height = img.naturalHeight ?? img.height
  c.getContext('2d').drawImage(img, 0, 0)
  return c
}

export const getPixels = (canvas) =>
  canvas.getContext('2d', { willReadFrequently: true }).getImageData(0, 0, canvas.width, canvas.height)

/** Peta 0/1: piksel yang termasuk lubang (hitam pekat atau sudah transparan). */
export function holeMask({ data, width, height }) {
  const mask = new Uint8Array(width * height)
  for (let i = 0, p = 0; p < mask.length; p++, i += 4) {
    const a = data[i + 3]
    mask[p] = a < 128 || (data[i] <= DARK_MAX && data[i + 1] <= DARK_MAX && data[i + 2] <= DARK_MAX) ? 1 : 0
  }
  return mask
}

/**
 * Isi wilayah tersambung (4 arah) mulai dari `start` pada piksel yang lolos `inside(p)`.
 * Mengembalikan kotak pembatas dan jumlah piksel; `seen` ditandai (boleh dipakai ulang antar panggilan).
 */
function flood(start, width, height, inside, seen, queue) {
  let head = 0
  let tail = 0
  queue[tail++] = start
  seen[start] = 1
  let minX = width, minY = height, maxX = 0, maxY = 0, count = 0
  while (head < tail) {
    const p = queue[head++]
    const x = p % width
    const y = (p - x) / width
    count++
    if (x < minX) minX = x
    if (x > maxX) maxX = x
    if (y < minY) minY = y
    if (y > maxY) maxY = y
    if (x > 0 && !seen[p - 1] && inside(p - 1)) (seen[p - 1] = 1), (queue[tail++] = p - 1)
    if (x < width - 1 && !seen[p + 1] && inside(p + 1)) (seen[p + 1] = 1), (queue[tail++] = p + 1)
    if (y > 0 && !seen[p - width] && inside(p - width)) (seen[p - width] = 1), (queue[tail++] = p - width)
    if (y < height - 1 && !seen[p + width] && inside(p + width)) (seen[p + width] = 1), (queue[tail++] = p + width)
  }
  return { minX, minY, maxX, maxY, count }
}

/** Kotak pembatas + 1 piksel (tepi anti-alias ikut masuk), dibatasi ke dalam gambar. */
function regionToSlot(r, width, height, cut) {
  const x = Math.max(0, r.minX - 1)
  const y = Math.max(0, r.minY - 1)
  return {
    x,
    y,
    w: Math.min(width, r.maxX + 2) - x,
    h: Math.min(height, r.maxY + 2) - y,
    cut,
    radius: 0,
  }
}

/** Urutan baca: baris demi baris dari atas, dalam satu baris dari kiri. */
export function sortReadingOrder(slots) {
  return [...slots].sort((a, b) => (Math.abs(a.y - b.y) < Math.min(a.h, b.h) / 2 ? a.x - b.x : a.y - b.y))
}

/**
 * Deteksi otomatis: setiap area hitam pekat / transparan yang cukup besar = satu lubang foto.
 * Mengembalikan { slots, notes } dengan slot berurutan baca dan cut "dark".
 */
export function detectHoles(pixels) {
  const { width, height } = pixels
  const total = width * height
  const mask = holeMask(pixels)
  const seen = new Uint8Array(total)
  const queue = new Int32Array(total)
  const inside = (p) => mask[p] === 1
  const minArea = total * MIN_HOLE_FRACTION
  const slots = []
  const notes = []
  let small = 0
  for (let p = 0; p < total; p++) {
    if (!mask[p] || seen[p]) continue
    const r = flood(p, width, height, inside, seen, queue)
    if (r.count < minArea) {
      small++
      continue
    }
    const slot = regionToSlot(r, width, height, 'dark')
    const fill = r.count / ((r.maxX - r.minX + 1) * (r.maxY - r.minY + 1))
    slot.fill = fill
    slots.push(slot)
  }
  const sorted = sortReadingOrder(slots)
  sorted.forEach((s, i) => {
    if (s.x === 0 || s.y === 0 || s.x + s.w === width || s.y + s.h === height)
      notes.push(`Lubang ${i + 1} menyentuh tepi gambar. Pastikan itu memang tempat foto, bukan latar.`)
    if (s.fill < 0.9)
      notes.push(`Lubang ${i + 1} tidak berbentuk kotak penuh. Foto tetap diisi ke kotak pembatasnya.`)
    delete s.fill
  })
  if (small) notes.push(`${small} area hitam kecil (mis. tulisan) diabaikan.`)
  if (sorted.length > MAX_SLOTS)
    notes.push(`Ditemukan ${sorted.length} lubang, maksimal ${MAX_SLOTS}. Matikan sebagian lubang.`)
  return { slots: sorted, notes }
}

/**
 * Tongkat ajaib: klik di (x, y).
 * - Di area hitam/transparan: ambil seluruh area hitam yang tersambung (cut "dark").
 * - Di warna lain: ambil area tersambung dengan warna mirip (toleransi), lalu kosongkan kotaknya (cut "rect").
 * Mengembalikan { slot } atau { error }.
 */
export function magicWand(pixels, x, y, tolerance = 32) {
  const { data, width, height } = pixels
  x = Math.floor(x)
  y = Math.floor(y)
  if (x < 0 || y < 0 || x >= width || y >= height) return { error: 'Klik di dalam gambar.' }
  const total = width * height
  const start = y * width + x
  const mask = holeMask(pixels)
  let inside
  let cut
  if (mask[start]) {
    inside = (p) => mask[p] === 1
    cut = 'dark'
  } else {
    const i = start * 4
    const [r0, g0, b0] = [data[i], data[i + 1], data[i + 2]]
    inside = (p) => {
      const j = p * 4
      return (
        Math.abs(data[j] - r0) <= tolerance &&
        Math.abs(data[j + 1] - g0) <= tolerance &&
        Math.abs(data[j + 2] - b0) <= tolerance
      )
    }
    cut = 'rect'
  }
  const r = flood(start, width, height, inside, new Uint8Array(total), new Int32Array(total))
  if (r.count < 64) return { error: 'Area yang diklik terlalu kecil.' }
  if ((r.maxX - r.minX + 1) * (r.maxY - r.minY + 1) > total * 0.7)
    return { error: 'Area yang diklik terlalu luas (kemungkinan latar). Klik di dalam kotak hitam.' }
  return { slot: regionToSlot(r, width, height, cut) }
}

const intRect = (s, width, height) => {
  const x0 = Math.max(0, Math.round(s.x))
  const y0 = Math.max(0, Math.round(s.y))
  const x1 = Math.min(width, Math.round(s.x + s.w))
  const y1 = Math.min(height, Math.round(s.y + s.h))
  return { x0, y0, x1, y1 }
}

/** cut "dark": piksel hitam di dalam kotak -> transparan, tepi anti-alias -> semi-transparan. */
function cutDark(src, out, width, height, s) {
  const { x0, y0, x1, y1 } = intRect(s, width, height)
  const isHole = (x, y) => {
    const i = (y * width + x) * 4
    return src[i + 3] < 128 || (src[i] <= DARK_MAX && src[i + 1] <= DARK_MAX && src[i + 2] <= DARK_MAX)
  }
  const luma = (i) => Math.max(src[i], src[i + 1], src[i + 2])
  for (let y = y0; y < y1; y++) {
    for (let x = x0; x < x1; x++) {
      const i = (y * width + x) * 4
      if (isHole(x, y)) {
        out[i + 3] = 0
        continue
      }
      // Piksel tepi: bersebelahan dengan lubang. Warna aslinya = campuran hitam dan warna bingkai di sisi
      // seberangnya (ref). Ubah menjadi warna ref dengan alpha sebanding kecerahannya.
      for (const [dx, dy] of [[1, 0], [-1, 0], [0, 1], [0, -1]]) {
        const nx = x + dx
        const ny = y + dy
        if (nx < x0 || ny < y0 || nx >= x1 || ny >= y1 || !isHole(nx, ny)) continue
        const rx = x - dx
        const ry = y - dy
        if (rx < 0 || ry < 0 || rx >= width || ry >= height || isHole(rx, ry)) break
        const j = (ry * width + rx) * 4
        const lr = luma(j)
        const lp = luma(i)
        if (lr > lp + 8) {
          out[i] = src[j]
          out[i + 1] = src[j + 1]
          out[i + 2] = src[j + 2]
          out[i + 3] = Math.round((src[i + 3] * lp) / lr)
        }
        break
      }
    }
  }
}

/**
 * Bingkai jadi: PNG asli dengan lubang transparan sesuai slot. Mengembalikan canvas seukuran gambar asli.
 * @param {ImageData} sourcePixels piksel PNG asli
 */
export function buildFrame(sourcePixels, slots) {
  const { width, height } = sourcePixels
  const canvas = document.createElement('canvas')
  canvas.width = width
  canvas.height = height
  const ctx = canvas.getContext('2d', { willReadFrequently: true })
  const dark = slots.filter((s) => (s.cut ?? 'rect') === 'dark')
  if (dark.length) {
    const out = new ImageData(new Uint8ClampedArray(sourcePixels.data), width, height)
    for (const s of dark) cutDark(sourcePixels.data, out.data, width, height, s)
    ctx.putImageData(out, 0, 0)
  } else {
    ctx.putImageData(sourcePixels, 0, 0)
  }
  ctx.globalCompositeOperation = 'destination-out'
  for (const s of slots) {
    if ((s.cut ?? 'rect') !== 'rect') continue
    const { x0, y0, x1, y1 } = intRect(s, width, height)
    ctx.beginPath()
    ctx.roundRect(x0, y0, x1 - x0, y1 - y0, Math.max(0, s.radius ?? 0))
    ctx.fill()
  }
  ctx.globalCompositeOperation = 'source-over'
  return canvas
}

/**
 * Persentase area slot yang terbuka (alpha < 128) pada bingkai jadi.
 * Rendah = foto tertutup bingkai (lubang belum dibuat atau slot salah tempat).
 */
export function openPercent(frameCanvas, slot) {
  const { x0, y0, x1, y1 } = intRect(slot, frameCanvas.width, frameCanvas.height)
  const w = x1 - x0
  const h = y1 - y0
  if (w <= 0 || h <= 0) return 0
  const data = frameCanvas.getContext('2d', { willReadFrequently: true }).getImageData(x0, y0, w, h).data
  let open = 0
  for (let p = 3; p < data.length; p += 4) if (data[p] < 128) open++
  return Math.round((open / (w * h)) * 100)
}

/** Masalah yang membuat template tidak bisa disimpan, dan catatan yang perlu dilihat designer. */
export function checkTemplate(frameCanvas, slots) {
  const problems = []
  const notes = []
  const { width, height } = frameCanvas
  if (!slots.length) problems.push('Belum ada lubang foto.')
  if (slots.length > MAX_SLOTS) problems.push(`Maksimal ${MAX_SLOTS} lubang foto (satu sesi mengambil ${MAX_SLOTS} foto).`)
  slots.forEach((s, i) => {
    if (s.w < 8 || s.h < 8) problems.push(`Lubang ${i + 1} terlalu kecil.`)
    if (s.x < 0 || s.y < 0 || s.x + s.w > width || s.y + s.h > height) problems.push(`Lubang ${i + 1} keluar dari gambar.`)
    slots.slice(i + 1).forEach((o, j) => {
      if (s.x < o.x + o.w && o.x < s.x + s.w && s.y < o.y + o.h && o.y < s.y + s.h)
        notes.push(`Lubang ${i + 1} bertumpuk dengan lubang ${i + j + 2}.`)
    })
    const pct = openPercent(frameCanvas, s)
    if (pct < 50)
      notes.push(
        s.cut === 'dark'
          ? `Lubang ${i + 1} hanya ${pct}% terbuka: area di dalamnya tidak hitam. Ganti jenis lubang ke "Kotak penuh".`
          : `Lubang ${i + 1} hanya ${pct}% terbuka.`,
      )
  })
  return { problems, notes }
}
