export class ApiError extends Error {
  /** @param {'network' | 'http'} kind */
  constructor(kind, status = 0) {
    super(kind === 'network' ? 'Server tidak bisa dihubungi' : `HTTP ${status}`)
    this.kind = kind
    this.status = status
  }

  /** Server mati, tidak terjangkau, atau error di sisi server (proxy Vite membalas 5xx saat server mati). */
  get serverDown() {
    return this.kind === 'network' || this.status >= 500
  }

  /** Perangkat belum/tidak lagi login ke admin (AdminSecret diganti atau cookie kedaluwarsa). */
  get unauthorized() {
    return this.status === 401
  }
}

/** Apakah perangkat ini masuk lewat kunci admin (cookie penanda dari server). */
export const isSignedIn = () => document.cookie.split('; ').includes('photobox_signed_in=1')

export const goToLogin = () => location.assign('/login')

/** Keluar dari perangkat ini; server menghapus cookie login lalu mengarahkan ke halaman kunci. */
export async function logout() {
  try {
    await fetch('/logout', { method: 'POST' })
  } finally {
    goToLogin()
  }
}

async function request(path, options) {
  let res
  try {
    res = await fetch(path, options)
  } catch {
    throw new ApiError('network')
  }
  if (!res.ok) throw new ApiError('http', res.status)
  return res.json()
}

export const getConfig = () => request('/api/config')

export const putConfig = (publicBaseUrl) =>
  request('/api/config', {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ publicBaseUrl }),
  })

export const listPhotos = () => request('/api/photos')

export const uploadPhoto = (blob) =>
  request('/api/photos', {
    method: 'POST',
    headers: { 'Content-Type': 'image/jpeg' },
    body: blob,
  })

/**
 * Kelompokkan foto template (main) + foto mentah ke satu sesi. Respons: { id, url }.
 * instagram: username tanpa "@" (huruf kecil), atau null jika tamu tidak mengisi.
 */
export const createSession = (main, photos, instagram = null) =>
  request('/api/sessions', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ main, photos, instagram }),
  })

/** Bentuk username Instagram yang valid: huruf kecil, angka, titik, garis bawah; maks 30; tanpa titik di awal/akhir. */
export const INSTAGRAM_MAX = 30
export const cleanInstagram = (text) =>
  text.toLowerCase().replace(/^@+/, '').replace(/[^a-z0-9._]/g, '').slice(0, INSTAGRAM_MAX)
export const isValidInstagram = (handle) =>
  /^[a-z0-9_](?:[a-z0-9._]{0,28}[a-z0-9_])?$/.test(handle) && !handle.includes('..')

export const listSessionsFiltered = (limit, q) =>
  request(`/api/sessions?limit=${limit}${q ? `&q=${encodeURIComponent(q)}` : ''}`)

export const listSessions = (limit) => request(limit ? `/api/sessions?limit=${limit}` : '/api/sessions')

// ---------- Monitor (admin) ----------

/** { sessions, sessionsToday, photos, photoBytes, loosePhotos, loosePhotoBytes, diskTotalBytes, diskFreeBytes, lastSessionAt } */
export const getStats = () => request('/api/stats')

/** { id, createdAt, folder, main, photos, previousMains, editAllowed, editsUsed } */
export const getSessionDetail = (id) => request(`/api/sessions/${id}`)

async function send(path, method) {
  let res
  try {
    res = await fetch(path, { method })
  } catch {
    throw new ApiError('network')
  }
  if (!res.ok) throw new ApiError('http', res.status)
  return res.status === 204 ? null : res.json()
}

export const deleteSession = (id) => send(`/api/sessions/${id}`, 'DELETE')
export const deletePhoto = (id) => send(`/api/photos/${id}`, 'DELETE')
/** Hapus foto lepas yang berumur lebih dari 15 menit. Respons: { deleted }. */
export const deleteLoosePhotos = () => send('/api/photos/loose', 'DELETE')

export const sessionZipUrl = (id) => `/api/sessions/${id}/zip`
export const sessionsZipUrl = (ids) => `/api/sessions/zip?ids=${ids.join(',')}`

/** Izinkan/cabut izin tamu mengedit sesi sendiri. Respons: { editAllowed, editsUsed, maxEdits }. */
export const setSessionEdit = (id, allowed) =>
  request(`/api/sessions/${id}/edit`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ allowed }),
  })

export const publicPageUrl = (baseUrl, id) => (baseUrl ? `${baseUrl}/p/${id}` : null)

export const publicSessionUrl = (baseUrl, id) => (baseUrl ? `${baseUrl}/s/${id}` : null)

export function uploadErrorMessage(e) {
  if (e instanceof ApiError && e.unauthorized)
    return 'Perangkat ini perlu login ulang. Minta operator memasukkan kunci admin, lalu coba lagi.'
  if (e instanceof ApiError && e.status === 408)
    return 'Koneksi ke server terlalu lambat. Periksa internet, lalu coba lagi.'
  if (e instanceof ApiError && e.serverDown)
    return 'Server tidak bisa dihubungi. Minta operator memeriksa server, lalu coba lagi.'
  return 'Foto gagal disimpan. Silakan coba lagi.'
}
