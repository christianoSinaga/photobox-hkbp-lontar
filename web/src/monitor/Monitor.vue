<script setup>
import { ref, computed, onMounted, onBeforeUnmount } from 'vue'
import {
  ApiError,
  getStats,
  listSessionsFiltered,
  getSessionDetail,
  deleteSession,
  deletePhoto,
  deleteLoosePhotos,
  setSessionEdit,
  sessionZipUrl,
  sessionsZipUrl,
  goToLogin,
  formatCode,
} from '../lib/api.js'
import { loadTemplateList } from '../lib/templates.js'

const POLL_MS = 5000
const PAGE_SIZE = 48
const NEW_BADGE_MS = 60_000

const stats = ref(null)
const sessions = ref([])
const limit = ref(PAGE_SIZE)
const filter = ref('') // saring sesi yang kodenya diawali angka ini
let filterTimer = 0
const lastUpdated = ref(null)
const connectionError = ref('')
const notice = ref('')
const selected = ref(new Set())
const detail = ref(null)
const detailLoading = ref(false)
const busy = ref(false)
const confirmDialog = ref(null) // { title, message, confirmLabel, action }

// Sesi yang muncul setelah halaman dibuka diberi tanda "Baru" selama 1 menit.
const firstSeen = new Map()
let knownLoaded = false
const now = ref(Date.now())

let pollTimer = 0
let clockTimer = 0

// ---------- Data ----------

async function refresh() {
  try {
    const [s, list] = await Promise.all([getStats(), listSessionsFiltered(limit.value, filter.value.trim())])
    stats.value = s
    for (const item of list) if (!firstSeen.has(item.id)) firstSeen.set(item.id, knownLoaded ? Date.now() : 0)
    knownLoaded = true
    sessions.value = list
    // Pilihan yang sesinya sudah terhapus dibuang.
    const ids = new Set(list.map((x) => x.id))
    selected.value = new Set([...selected.value].filter((id) => ids.has(id)))
    lastUpdated.value = new Date()
    connectionError.value = ''
  } catch (e) {
    handleError(e)
  }
}

function handleError(e) {
  console.error(e)
  if (e instanceof ApiError && e.unauthorized) {
    goToLogin()
    return
  }
  connectionError.value =
    e instanceof ApiError && e.serverDown
      ? 'Server tidak bisa dihubungi. Data di bawah mungkin bukan yang terbaru.'
      : 'Permintaan ke server gagal.'
}

function onFilterInput() {
  clearTimeout(filterTimer)
  filterTimer = setTimeout(() => {
    limit.value = PAGE_SIZE
    refresh()
  }, 300)
}

function loadMore() {
  limit.value += PAGE_SIZE
  refresh()
}

const isNew = (id) => {
  const t = firstSeen.get(id)
  return t > 0 && now.value - t < NEW_BADGE_MS
}

// ---------- Format ----------

const dateFmt = new Intl.DateTimeFormat('id-ID', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })
const timeFmt = new Intl.DateTimeFormat('id-ID', { hour: '2-digit', minute: '2-digit', second: '2-digit' })
const relFmt = new Intl.RelativeTimeFormat('id-ID', { numeric: 'auto' })

const formatDate = (iso) => dateFmt.format(new Date(iso))

function formatAgo(iso) {
  if (!iso) return '–'
  const sec = Math.round((new Date(iso).getTime() - now.value) / 1000)
  if (Math.abs(sec) < 60) return 'baru saja'
  const min = Math.round(sec / 60)
  if (Math.abs(min) < 60) return relFmt.format(min, 'minute')
  const hour = Math.round(min / 60)
  if (Math.abs(hour) < 24) return relFmt.format(hour, 'hour')
  return relFmt.format(Math.round(hour / 24), 'day')
}

function formatBytes(bytes) {
  if (bytes == null) return '–'
  const units = ['B', 'KB', 'MB', 'GB', 'TB']
  let v = bytes
  let u = 0
  while (v >= 1024 && u < units.length - 1) {
    v /= 1024
    u++
  }
  return `${v.toLocaleString('id-ID', { maximumFractionDigits: v < 10 && u > 0 ? 1 : 0 })} ${units[u]}`
}

const disk = computed(() => {
  const s = stats.value
  if (!s?.diskTotalBytes) return null
  const used = s.diskTotalBytes - s.diskFreeBytes
  const percent = Math.round((used / s.diskTotalBytes) * 100)
  return { used, percent, level: percent >= 90 ? 'danger' : percent >= 80 ? 'warn' : 'ok' }
})

// Perkiraan sisa kapasitas berdasarkan rata-rata ukuran per sesi.
const capacityLeft = computed(() => {
  const s = stats.value
  if (!s?.diskFreeBytes || !s.sessions) return null
  const avg = s.photoBytes / s.sessions
  return avg > 0 ? Math.floor(s.diskFreeBytes / avg) : null
})

// ---------- Pilih banyak ----------

const allSelected = computed(() => sessions.value.length > 0 && selected.value.size === sessions.value.length)

function toggleSelect(id) {
  const next = new Set(selected.value)
  next.has(id) ? next.delete(id) : next.add(id)
  selected.value = next
}

function toggleSelectAll() {
  selected.value = allSelected.value ? new Set() : new Set(sessions.value.map((s) => s.id))
}

const selectedZipUrl = computed(() => (selected.value.size ? sessionsZipUrl([...selected.value]) : '#'))

// ---------- Detail ----------

async function openDetail(id) {
  detailLoading.value = true
  detail.value = { id }
  try {
    detail.value = await getSessionDetail(id)
  } catch (e) {
    detail.value = null
    handleError(e)
  } finally {
    detailLoading.value = false
  }
}

async function reloadDetail() {
  if (detail.value?.id) detail.value = await getSessionDetail(detail.value.id)
}

async function toggleEdit(allowed) {
  try {
    await setSessionEdit(detail.value.id, allowed)
    await Promise.all([reloadDetail(), refresh()])
  } catch (e) {
    handleError(e)
  }
}

// ---------- Hapus (selalu lewat konfirmasi) ----------

function ask(title, message, confirmLabel, action) {
  confirmDialog.value = { title, message, confirmLabel, action }
}

async function runConfirmed() {
  const dialog = confirmDialog.value
  confirmDialog.value = null
  busy.value = true
  try {
    await dialog.action()
  } catch (e) {
    if (e instanceof ApiError && e.status === 409) notice.value = 'Foto berbingkai utama tidak bisa dihapus sendiri. Hapus sesinya.'
    else handleError(e)
  } finally {
    busy.value = false
    refresh()
  }
}

function confirmDeleteSession(id, label) {
  ask(
    'Hapus sesi ini?',
    `Semua foto ${label} (foto berbingkai, foto asli, dan versi edit) dihapus permanen dari server. Link QR tamu tidak akan bisa dibuka lagi.`,
    'Hapus Permanen',
    async () => {
      await deleteSession(id)
      if (detail.value?.id === id) detail.value = null
      notice.value = 'Sesi dihapus.'
    },
  )
}

function confirmDeleteSelected() {
  const ids = [...selected.value]
  ask(
    `Hapus ${ids.length} sesi?`,
    'Semua foto di sesi-sesi terpilih dihapus permanen dari server. Pastikan sudah diunduh jika masih dibutuhkan.',
    `Hapus ${ids.length} Sesi`,
    async () => {
      for (const id of ids) await deleteSession(id)
      selected.value = new Set()
      notice.value = `${ids.length} sesi dihapus.`
    },
  )
}

function confirmDeletePhoto(id) {
  ask('Hapus foto ini?', 'Foto ini dihapus permanen dan tidak tampil lagi di halaman tamu.', 'Hapus Foto', async () => {
    await deletePhoto(id)
    await reloadDetail()
    notice.value = 'Foto dihapus.'
  })
}

function confirmDeleteLoose() {
  ask(
    'Bersihkan foto lepas?',
    'Foto lepas adalah foto yang ter-upload tapi sesinya tidak jadi (mis. tamu membatalkan). Foto yang lebih baru dari 15 menit tidak ikut dihapus.',
    'Bersihkan',
    async () => {
      const res = await deleteLoosePhotos()
      notice.value = `${res.deleted} foto lepas dihapus.`
    },
  )
}

// ---------- Bingkai foto (bawaan + buatan designer yang aktif) ----------

const framesOpen = ref(false)
const frameList = ref(null) // null = belum dimuat
const framesError = ref('')

// Dikelompokkan per desain: varian (mis. 6 foto dan 2 foto) dari desain yang sama tampil berdampingan.
const frameGroups = computed(() => {
  const groups = new Map()
  for (const t of frameList.value ?? []) {
    const g = t.group || t.id
    if (!groups.has(g)) groups.set(g, { id: g, name: t.name, custom: t.custom, items: [] })
    groups.get(g).items.push(t)
  }
  for (const g of groups.values()) g.items.sort((a, b) => b.slots.length - a.slots.length)
  return [...groups.values()]
})

async function loadFrames() {
  framesError.value = ''
  try {
    frameList.value = await loadTemplateList()
  } catch (e) {
    console.error(e)
    framesError.value = 'Daftar bingkai gagal dimuat.'
  }
}

function onFramesToggle(e) {
  framesOpen.value = e.target.open
  if (framesOpen.value) loadFrames()
}

// ---------- Siklus ----------

function onKey(e) {
  if (e.key !== 'Escape') return
  if (confirmDialog.value) confirmDialog.value = null
  else detail.value = null
}

onMounted(() => {
  refresh()
  pollTimer = setInterval(refresh, POLL_MS)
  clockTimer = setInterval(() => (now.value = Date.now()), 1000)
  window.addEventListener('keydown', onKey)
})

onBeforeUnmount(() => {
  clearInterval(pollTimer)
  clearInterval(clockTimer)
  window.removeEventListener('keydown', onKey)
})
</script>

<template>
  <div class="monitor">
    <header class="top">
      <div>
        <p class="eyebrow">Photobox · Admin</p>
        <h1>Monitor Foto</h1>
      </div>
      <div class="live" :class="{ offline: connectionError }">
        <span class="dot"></span>
        <span v-if="lastUpdated">
          {{ connectionError ? 'Terputus' : 'Live' }} · diperbarui {{ timeFmt.format(lastUpdated) }}
        </span>
        <span v-else>Memuat…</span>
      </div>
      <a class="btn small ghost" href="/designer">Desain Bingkai</a>
      <a class="btn small ghost" href="/">Buka Photobox</a>
    </header>

    <p v-if="connectionError" class="banner danger">{{ connectionError }}</p>
    <p v-if="notice" class="banner" @click="notice = ''">{{ notice }} <span class="close">✕</span></p>

    <!-- ========== Ringkasan ========== -->
    <section v-if="stats" class="stats">
      <div class="stat">
        <span class="label">Tamu</span>
        <span class="value">{{ stats.sessions }}</span>
        <span class="sub">{{ stats.sessionsToday }} hari ini</span>
      </div>
      <div class="stat">
        <span class="label">Foto tersimpan</span>
        <span class="value">{{ stats.photos }}</span>
        <span class="sub">{{ formatBytes(stats.photoBytes) }}</span>
      </div>
      <div class="stat" :class="disk?.level">
        <span class="label">Disk server</span>
        <template v-if="disk">
          <span class="value">{{ disk.percent }}%</span>
          <div class="bar"><div :style="{ width: `${disk.percent}%` }"></div></div>
          <span class="sub">
            Sisa {{ formatBytes(stats.diskFreeBytes) }} dari {{ formatBytes(stats.diskTotalBytes) }}
            <template v-if="capacityLeft !== null"> · ±{{ capacityLeft.toLocaleString('id-ID') }} tamu lagi</template>
          </span>
        </template>
        <span v-else class="value">–</span>
      </div>
      <div class="stat">
        <span class="label">Sesi terakhir</span>
        <span class="value small">{{ formatAgo(stats.lastSessionAt) }}</span>
        <span class="sub">{{ stats.lastSessionAt ? formatDate(stats.lastSessionAt) : 'Belum ada' }}</span>
      </div>
      <div class="stat">
        <span class="label">Foto lepas</span>
        <span class="value">{{ stats.loosePhotos }}</span>
        <span class="sub">
          {{ formatBytes(stats.loosePhotoBytes) }}
          <button v-if="stats.loosePhotos" class="link" :disabled="busy" @click="confirmDeleteLoose">Bersihkan</button>
        </span>
      </div>
    </section>

    <!-- ========== Bingkai foto ========== -->
    <details class="frames" @toggle="onFramesToggle">
      <summary>
        <span class="frames-title">Bingkai foto</span>
        <span v-if="frameList" class="frames-count">
          {{ frameGroups.length }} desain · {{ frameList.length }} bingkai
        </span>
        <span class="frames-hint">yang bisa dipilih tamu di photobox</span>
      </summary>
      <div v-if="framesOpen" class="frames-body">
        <p v-if="framesError" class="banner danger">{{ framesError }}</p>
        <div v-else-if="!frameList" class="loading"><span class="spinner"></span> Memuat bingkai…</div>
        <p v-else-if="!frameList.length" class="empty">Belum ada bingkai.</p>
        <div v-else class="frame-groups">
          <article v-for="g in frameGroups" :key="g.id" class="frame-group">
            <header>
              <span class="frame-name">{{ g.name }}</span>
              <span v-if="g.custom" class="badge">Designer</span>
            </header>
            <div class="frame-items">
              <a
                v-for="t in g.items"
                :key="t.id"
                class="frame-item"
                :href="t.frame"
                target="_blank"
                rel="noopener"
                :title="`${t.name} · ${t.width}×${t.height}`"
              >
                <img :src="t.frame" loading="lazy" decoding="async" alt="" />
                <span>{{ t.slots.length }} foto</span>
              </a>
            </div>
          </article>
        </div>
        <div class="frames-actions">
          <button class="btn small ghost" @click="loadFrames">Muat Ulang</button>
          <a class="btn small ghost" href="/designer">Tambah / Ubah di Designer</a>
        </div>
      </div>
    </details>

    <!-- ========== Daftar sesi ========== -->
    <section class="toolbar">
      <label class="filter">
        <span>#</span>
        <input v-model="filter" placeholder="cari kode foto" inputmode="numeric" maxlength="6" @input="onFilterInput" />
      </label>
      <label class="check">
        <input type="checkbox" :checked="allSelected" :disabled="!sessions.length" @change="toggleSelectAll" />
        <span>{{ selected.size ? `${selected.size} dipilih` : 'Pilih semua' }}</span>
      </label>
      <div class="actions">
        <a class="btn small" :class="{ disabled: !selected.size }" :href="selectedZipUrl" download>
          Download ZIP{{ selected.size ? ` (${selected.size})` : '' }}
        </a>
        <button class="btn small danger" :disabled="!selected.size || busy" @click="confirmDeleteSelected">
          Hapus{{ selected.size ? ` (${selected.size})` : '' }}
        </button>
      </div>
    </section>

    <section class="grid">
      <article
        v-for="s in sessions"
        :key="s.id"
        class="card"
        :class="{ picked: selected.has(s.id) }"
      >
        <label class="card-check" @click.stop>
          <input type="checkbox" :checked="selected.has(s.id)" @change="toggleSelect(s.id)" />
        </label>
        <button class="card-image" @click="openDetail(s.id)">
          <img :src="`/f/${s.main}`" loading="lazy" decoding="async" alt="" />
        </button>
        <div class="card-info">
          <span class="who">
            <span class="handle" :class="{ none: !s.code }">{{ s.code ? formatCode(s.code) : 'tanpa kode' }}</span>
            <span class="time">{{ formatDate(s.createdAt) }}</span>
          </span>
          <span class="badges">
            <span v-if="isNew(s.id)" class="badge new">Baru</span>
            <span v-if="s.editAllowed" class="badge">Edit aktif</span>
          </span>
        </div>
      </article>
      <p v-if="stats && !sessions.length" class="empty">Belum ada sesi foto.</p>
    </section>

    <div v-if="stats && sessions.length >= limit" class="more">
      <button class="btn small ghost" @click="loadMore">
        Tampilkan lebih banyak ({{ sessions.length }} ditampilkan)
      </button>
    </div>

    <!-- ========== Detail sesi ========== -->
    <div v-if="detail" class="overlay" @click.self="detail = null">
      <div class="sheet">
        <header class="sheet-head">
          <div>
            <p class="eyebrow">Sesi tamu</p>
            <h2>{{ detail.code ? `Kode ${formatCode(detail.code)}` : 'Sesi tamu' }}</h2>
            <p v-if="detail.createdAt" class="sub-date">{{ formatDate(detail.createdAt) }}</p>
            <p v-if="detail.folder" class="mono">{{ detail.folder }}</p>
          </div>
          <button class="btn small ghost" @click="detail = null">Tutup</button>
        </header>

        <div v-if="detailLoading" class="loading"><span class="spinner"></span> Memuat foto…</div>
        <template v-else-if="detail.main">
          <div class="sheet-actions">
            <a class="btn small" :href="sessionZipUrl(detail.id)" download>Download Semua (ZIP)</a>
            <a class="btn small ghost" :href="`/s/${detail.id}`" target="_blank" rel="noopener">Halaman tamu</a>
            <label class="check">
              <input type="checkbox" :checked="detail.editAllowed" @change="toggleEdit($event.target.checked)" />
              <span>Izinkan tamu edit sendiri</span>
            </label>
            <button class="btn small danger" :disabled="busy" @click="confirmDeleteSession(detail.id, 'tamu ini')">
              Hapus Sesi
            </button>
          </div>

          <h3>Foto berbingkai</h3>
          <div class="photos">
            <figure class="photo main">
              <a :href="`/f/${detail.main}`" target="_blank" rel="noopener"><img :src="`/f/${detail.main}`" alt="" /></a>
              <figcaption>
                <a class="link" :href="`/d/${detail.main}`" download>Download</a>
              </figcaption>
            </figure>
          </div>

          <h3>Foto asli ({{ detail.photos.length }})</h3>
          <div class="photos">
            <figure v-for="(id, i) in detail.photos" :key="id" class="photo">
              <a :href="`/f/${id}`" target="_blank" rel="noopener"><img :src="`/f/${id}`" loading="lazy" alt="" /></a>
              <figcaption>
                <span>Foto {{ i + 1 }}</span>
                <a class="link" :href="`/d/${id}`" download>Download</a>
                <button class="link danger" :disabled="busy" @click="confirmDeletePhoto(id)">Hapus</button>
              </figcaption>
            </figure>
          </div>

          <template v-if="detail.previousMains.length">
            <h3>Versi sebelumnya ({{ detail.previousMains.length }})</h3>
            <div class="photos">
              <figure v-for="(id, i) in detail.previousMains" :key="id" class="photo">
                <a :href="`/f/${id}`" target="_blank" rel="noopener"><img :src="`/f/${id}`" loading="lazy" alt="" /></a>
                <figcaption>
                  <span>{{ i === detail.previousMains.length - 1 ? 'Asli kiosk' : `Versi ${detail.previousMains.length - i}` }}</span>
                  <a class="link" :href="`/d/${id}`" download>Download</a>
                  <button class="link danger" :disabled="busy" @click="confirmDeletePhoto(id)">Hapus</button>
                </figcaption>
              </figure>
            </div>
          </template>
        </template>
      </div>
    </div>

    <!-- ========== Konfirmasi ========== -->
    <div v-if="confirmDialog" class="overlay confirm-overlay" @click.self="confirmDialog = null">
      <div class="confirm">
        <h2>{{ confirmDialog.title }}</h2>
        <p>{{ confirmDialog.message }}</p>
        <div class="confirm-actions">
          <button class="btn small ghost" @click="confirmDialog = null">Batal</button>
          <button class="btn small danger" @click="runConfirmed">{{ confirmDialog.confirmLabel }}</button>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
/* Halaman ini bukan kiosk: boleh scroll dan teks bisa dipilih. */
.monitor {
  height: 100%;
  overflow-y: auto;
  padding: 28px clamp(16px, 4vw, 48px) 48px;
  user-select: text;
  -webkit-user-select: text;
}

.top {
  display: flex;
  align-items: flex-end;
  gap: 20px;
  flex-wrap: wrap;
  margin-bottom: 24px;
}

.top > div:first-child {
  flex: 1;
}

h1 {
  margin: 6px 0 0;
  font-size: clamp(1.6rem, 3vw, 2.2rem);
  letter-spacing: -0.02em;
}

.live {
  display: flex;
  align-items: center;
  gap: 8px;
  color: var(--text-muted);
  font-size: 0.9rem;
}

.live .dot {
  width: 9px;
  height: 9px;
  border-radius: 50%;
  background: #6fcf8f;
  box-shadow: 0 0 0 4px rgba(111, 207, 143, 0.18);
  animation: pulse 2s ease-in-out infinite;
}

.live.offline .dot {
  background: var(--red);
  box-shadow: 0 0 0 4px rgba(163, 58, 55, 0.25);
  animation: none;
}

@keyframes pulse {
  50% {
    opacity: 0.4;
  }
}

.btn.small {
  min-height: 42px;
  padding: 0 16px;
  font-size: 0.95rem;
  text-decoration: none;
}

.btn.danger {
  background: rgba(163, 58, 55, 0.18);
  border-color: rgba(163, 58, 55, 0.6);
  color: #f0b4ae;
}

.btn.disabled {
  opacity: 0.4;
  pointer-events: none;
}

.banner {
  margin: 0 0 16px;
  padding: 12px 16px;
  border-radius: 12px;
  background: var(--gold-soft);
  border: 1px solid rgba(201, 164, 92, 0.4);
  cursor: pointer;
}

.banner.danger {
  background: rgba(163, 58, 55, 0.18);
  border-color: rgba(163, 58, 55, 0.5);
  cursor: default;
}

.banner .close {
  float: right;
  opacity: 0.6;
}

/* ---------- Ringkasan ---------- */

.stats {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(190px, 1fr));
  gap: 14px;
  margin-bottom: 28px;
}

.stat {
  display: flex;
  flex-direction: column;
  gap: 6px;
  padding: 18px;
  border-radius: var(--radius);
  border: 1px solid var(--line);
  background: var(--surface);
}

.stat .label {
  font-size: 0.75rem;
  font-weight: 700;
  letter-spacing: 0.14em;
  text-transform: uppercase;
  color: var(--text-muted);
}

.stat .value {
  font-size: 2rem;
  font-weight: 700;
  font-variant-numeric: tabular-nums;
  line-height: 1.1;
}

.stat .value.small {
  font-size: 1.4rem;
}

.stat .sub {
  color: var(--text-muted);
  font-size: 0.9rem;
}

.stat .bar {
  height: 6px;
  border-radius: 999px;
  background: var(--line);
  overflow: hidden;
}

.stat .bar > div {
  height: 100%;
  background: var(--gold);
}

.stat.warn .value {
  color: #f0c36b;
}

.stat.warn .bar > div {
  background: #f0c36b;
}

.stat.danger .value {
  color: #e3928c;
}

.stat.danger .bar > div {
  background: #e3928c;
}

/* ---------- Daftar ---------- */

/* ---------- Bingkai foto ---------- */

.frames {
  margin-bottom: 24px;
  border-radius: var(--radius);
  border: 1px solid var(--line);
  background: var(--surface);
}

.frames summary {
  display: flex;
  align-items: baseline;
  flex-wrap: wrap;
  gap: 8px 14px;
  padding: 16px 18px;
  cursor: pointer;
  list-style: none;
}

.frames summary::-webkit-details-marker {
  display: none;
}

.frames summary::before {
  content: '▸';
  color: var(--gold);
  transition: transform 0.15s;
}

.frames[open] summary::before {
  transform: rotate(90deg);
}

.frames-title {
  font-weight: 700;
}

.frames-count {
  color: var(--gold);
  font-size: 0.95rem;
}

.frames-hint {
  color: var(--text-muted);
  font-size: 0.9rem;
}

.frames-body {
  padding: 0 18px 18px;
}

.frame-groups {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(270px, 1fr));
  gap: 14px;
}

.frame-group {
  display: flex;
  flex-direction: column;
  gap: 10px;
  padding: 12px;
  border-radius: 10px;
  border: 1px solid var(--line);
}

.frame-group header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}

.frame-name {
  font-weight: 600;
  font-size: 0.95rem;
}

.frame-items {
  display: flex;
  flex-wrap: wrap;
  gap: 10px;
}

.frame-item {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 6px;
  color: var(--text-muted);
  font-size: 0.85rem;
  text-decoration: none;
}

.frame-item img {
  height: 170px;
  max-width: 100%;
  object-fit: contain;
  border-radius: 4px;
  /* Lubang foto transparan ditampilkan sebagai kotak-kotak, supaya terlihat jelas. */
  background: repeating-conic-gradient(#3a4a43 0% 25%, #2a3832 0% 50%) 0 0 / 16px 16px;
}

.frame-item:hover span {
  color: var(--gold);
}

.frames-actions {
  display: flex;
  gap: 10px;
  margin-top: 16px;
}

.toolbar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  flex-wrap: wrap;
  margin-bottom: 14px;
}

.toolbar .actions {
  display: flex;
  gap: 10px;
}

.check {
  display: inline-flex;
  align-items: center;
  gap: 10px;
  cursor: pointer;
}

.check input,
.card-check input {
  width: 20px;
  height: 20px;
  accent-color: var(--gold);
}

.grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(170px, 1fr));
  gap: 14px;
}

.card {
  position: relative;
  border-radius: 14px;
  border: 2px solid transparent;
  background: var(--surface);
  overflow: hidden;
  transition: border-color 0.15s;
}

.card.picked {
  border-color: var(--gold);
}

.card-check {
  position: absolute;
  top: 8px;
  left: 8px;
  z-index: 1;
  display: flex;
  padding: 6px;
  border-radius: 8px;
  background: rgba(12, 22, 18, 0.7);
}

.card-image {
  display: block;
  width: 100%;
  padding: 0;
  border: none;
  background: #000;
}

.card-image img {
  display: block;
  width: 100%;
  aspect-ratio: 2 / 3;
  object-fit: contain;
}

.filter {
  display: flex;
  align-items: center;
  gap: 6px;
  flex: 1 1 260px;
  max-width: 420px;
  padding: 0 14px;
  border-radius: 12px;
  border: 1px solid var(--line-strong);
  background: var(--surface);
}

.filter span {
  color: var(--gold);
  font-weight: 700;
}

.filter input {
  flex: 1;
  min-width: 0;
  padding: 11px 2px;
  border: none;
  outline: none;
  background: transparent;
  color: var(--text);
  font: inherit;
}

.who {
  display: flex;
  flex-direction: column;
  min-width: 0;
}

.handle {
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
  font-weight: 700;
}

.handle.none {
  color: var(--text-muted);
  font-weight: 500;
}

.who .time {
  color: var(--text-muted);
  font-size: 0.8rem;
}

.sub-date {
  margin: 0 0 4px;
  color: var(--text-muted);
}

.card-info {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  padding: 10px 12px;
  font-size: 0.9rem;
}

.badges {
  display: flex;
  gap: 6px;
}

.badge {
  padding: 2px 8px;
  border-radius: 999px;
  background: var(--gold-soft);
  color: var(--gold);
  font-size: 0.72rem;
  font-weight: 700;
  white-space: nowrap;
}

.badge.new {
  background: rgba(111, 207, 143, 0.18);
  color: #8fe0a8;
}

.empty {
  grid-column: 1 / -1;
  color: var(--text-muted);
}

.more {
  display: flex;
  justify-content: center;
  margin-top: 24px;
}

.link {
  border: none;
  background: none;
  padding: 0;
  color: var(--gold);
  font: inherit;
  font-weight: 600;
  text-decoration: none;
  cursor: pointer;
}

.link.danger {
  color: #e3928c;
}

.link:disabled {
  opacity: 0.4;
}

/* ---------- Detail ---------- */

.overlay {
  position: fixed;
  inset: 0;
  z-index: 10;
  display: flex;
  justify-content: flex-end;
  background: rgba(0, 0, 0, 0.6);
}

.sheet {
  width: min(900px, 100%);
  height: 100%;
  overflow-y: auto;
  padding: 24px clamp(16px, 3vw, 32px) 40px;
  background: var(--bg);
  border-left: 1px solid var(--line);
}

.sheet-head {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 16px;
}

.sheet-head h2 {
  margin: 6px 0 4px;
  font-size: 1.5rem;
}

.mono {
  margin: 0;
  font-family: ui-monospace, Consolas, monospace;
  font-size: 0.85rem;
  color: var(--text-muted);
  word-break: break-all;
}

.sheet-actions {
  display: flex;
  align-items: center;
  gap: 12px;
  flex-wrap: wrap;
  margin: 20px 0 8px;
  padding: 14px;
  border-radius: 12px;
  border: 1px solid var(--line);
  background: var(--surface);
}

.sheet-actions .danger {
  margin-left: auto;
}

h3 {
  margin: 24px 0 10px;
  font-size: 0.8rem;
  font-weight: 700;
  letter-spacing: 0.14em;
  text-transform: uppercase;
  color: var(--text-muted);
}

.photos {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(160px, 1fr));
  gap: 12px;
}

.photo {
  margin: 0;
  border-radius: 10px;
  overflow: hidden;
  background: var(--surface);
}

.photo.main {
  max-width: 280px;
}

.photo img {
  display: block;
  width: 100%;
  background: #000;
}

.photo figcaption {
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 8px 10px;
  font-size: 0.85rem;
}

.photo figcaption span {
  flex: 1;
  color: var(--text-muted);
}

.loading {
  padding: 40px 0;
  color: var(--text-muted);
}

/* ---------- Konfirmasi ---------- */

.confirm-overlay {
  z-index: 20;
  align-items: center;
  justify-content: center;
  padding: 16px;
}

.confirm {
  width: min(460px, 100%);
  padding: 24px;
  border-radius: 16px;
  border: 1px solid var(--line);
  background: var(--surface);
}

.confirm h2 {
  margin: 0 0 10px;
  font-size: 1.3rem;
}

.confirm p {
  margin: 0;
  color: var(--text-muted);
  line-height: 1.5;
}

.confirm-actions {
  display: flex;
  justify-content: flex-end;
  gap: 10px;
  margin-top: 22px;
}
</style>
