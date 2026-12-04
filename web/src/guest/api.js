import { ApiError } from '../lib/api.js'

/** Route publik editor tamu (port 3000). Lihat server/Program.cs bagian "Edit oleh tamu". */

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

/** { allowed, editsLeft, main, photos: string[] } */
export const getGuestSession = (sessionId) => request(`/e/${sessionId}/session`)

/** Simpan hasil edit. Respons: { main, editsLeft }. 403 = izin edit sudah tidak aktif. */
export const saveGuestEdit = (sessionId, blob) =>
  request(`/e/${sessionId}/bingkai`, {
    method: 'POST',
    headers: { 'Content-Type': 'image/jpeg' },
    body: blob,
  })

/** Id sesi dari alamat /e/{id}; saat development juga bisa lewat ?s={id} di guest.html. */
export function sessionIdFromLocation() {
  const fromPath = location.pathname.match(/^\/e\/([a-f0-9]{16})\/?$/)?.[1]
  const fromQuery = new URLSearchParams(location.search).get('s')
  const id = fromPath ?? fromQuery
  return id && /^[a-f0-9]{16}$/.test(id) ? id : null
}
