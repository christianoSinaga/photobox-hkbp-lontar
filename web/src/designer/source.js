import { loadImage } from '../lib/templates.js'
import { getPixels, imageToCanvas } from './frameCut.js'

/** Batas yang sama dengan server (TemplateStore.cs). */
export const MAX_FILE_BYTES = 15 * 1024 * 1024
export const MAX_SIDE = 6000

const toPng = (canvas) =>
  new Promise((resolve, reject) =>
    canvas.toBlob((b) => (b ? resolve(b) : reject(new Error('Gagal membuat PNG.'))), 'image/png'),
  )

/**
 * Gambar asli dari designer: { canvas, pixels, blob, fileName }.
 * blob = PNG yang dikirim ke server sebagai file asli (null = tidak perlu dikirim ulang).
 */
async function fromImage(img, blob, fileName) {
  const canvas = imageToCanvas(img)
  if (canvas.width > MAX_SIDE || canvas.height > MAX_SIDE)
    throw new Error(`Ukuran gambar maksimal ${MAX_SIDE}×${MAX_SIDE} piksel.`)
  return { canvas, pixels: getPixels(canvas), blob, fileName }
}

/** File dari komputer designer. PNG dikirim apa adanya; JPG dari Canva diubah ke PNG dulu. */
export async function loadSourceFile(file) {
  if (!/^image\/(png|jpeg)$/.test(file.type)) throw new Error('Pilih file PNG hasil unduhan Canva.')
  if (file.size > MAX_FILE_BYTES) throw new Error('File maksimal 15 MB.')
  const url = URL.createObjectURL(file)
  try {
    const img = await loadImage(url)
    const source = await fromImage(img, file.type === 'image/png' ? file : null, file.name)
    if (!source.blob) source.blob = await toPng(source.canvas)
    return source
  } finally {
    URL.revokeObjectURL(url)
  }
}

/** PNG asli template yang sudah tersimpan (tidak perlu dikirim ulang saat disimpan). */
export async function loadSourceUrl(url, fileName) {
  return fromImage(await loadImage(url), null, fileName)
}

/** "Desain tanpa judul (3).png" -> "Desain tanpa judul (3)" */
export const nameFromFile = (fileName) =>
  (fileName ?? '').replace(/\.(png|jpe?g)$/i, '').replace(/[_]+/g, ' ').trim().slice(0, 60) || 'Bingkai baru'

export const canvasToPng = toPng
