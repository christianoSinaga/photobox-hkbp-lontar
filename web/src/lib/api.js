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
 * Kelompokkan foto template (main) + foto mentah ke satu sesi.
 * Respons: { id, url, code } — code = kode 6 angka untuk mencari foto di halaman utama domain tamu.
 */
export const createSession = (main, photos) =>
  request('/api/sessions', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ main, photos }),
  })

/** "482915" -> "482 915" supaya mudah dibaca dan dicatat. */
export const formatCode = (code) => (code ? `${code.slice(0, 3)} ${code.slice(3)}` : '')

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

// ---------- Designer bingkai (admin) ----------

/** Template buatan designer: [{ id, name, width, height, slots, mode, active, createdAt, updatedAt }] */
export const listCustomTemplates = () => request('/api/templates')

export const customTemplateFrameUrl = (t) => `/api/templates/${t.id}/frame?v=${encodeURIComponent(t.updatedAt)}`
export const customTemplateSourceUrl = (t) => `/api/templates/${t.id}/source?v=${encodeURIComponent(t.updatedAt)}`

/**
 * Simpan template baru (id null) atau perbarui. meta = { name, slots, mode, active };
 * frame = Blob PNG dengan lubang transparan; source = Blob/File PNG asli (boleh null saat memperbarui).
 * Error dari server ({ error }) dilempar sebagai Error dengan pesan itu.
 */
export async function saveCustomTemplate(id, meta, frame, source) {
  const form = new FormData()
  form.append('meta', JSON.stringify(meta))
  form.append('frame', frame, 'frame.png')
  if (source) form.append('source', source, 'source.png')
  let res
  try {
    res = await fetch(id ? `/api/templates/${id}` : '/api/templates', { method: id ? 'PUT' : 'POST', body: form })
  } catch {
    throw new ApiError('network')
  }
  if (res.status === 400) {
    const body = await res.json().catch(() => null)
    throw new Error(body?.error ?? 'Data bingkai ditolak server.')
  }
  if (!res.ok) throw new ApiError('http', res.status)
  return res.json()
}

export const setCustomTemplateActive = (id, active) =>
  request(`/api/templates/${id}/active`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ active }),
  })

export const deleteCustomTemplate = (id) => send(`/api/templates/${id}`, 'DELETE')
