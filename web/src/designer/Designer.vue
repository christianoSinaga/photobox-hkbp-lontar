<script setup>
import { computed, nextTick, onMounted, ref, shallowRef } from 'vue'
import { loadTemplateList } from '../lib/templates.js'
import FrameEditor from './FrameEditor.vue'
import { detectHoles, MAX_SLOTS } from './frameCut.js'
import { loadSourceFile, loadSourceUrl, nameFromFile } from './source.js'
import {
  customTemplateFrameUrl,
  customTemplateSourceUrl,
  deleteCustomTemplate,
  goToLogin,
  listCustomTemplates,
  setCustomTemplateActive,
} from '../lib/api.js'

const screen = ref('list') // list | choose | edit
const templates = ref([])
const listState = ref('loading') // loading | ready | error
const notice = ref('')
const busy = ref(false)
const dragOver = ref(false)
const fileInput = ref(null)

/** PNG baru yang menunggu pilihan mode: { source, detection } */
const pending = shallowRef(null)
const chooseCanvas = ref(null)
/** Data untuk FrameEditor: { source, initial } */
const editing = shallowRef(null)

const dateFmt = new Intl.DateTimeFormat('id-ID', { day: 'numeric', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit' })

async function loadList() {
  listState.value = 'loading'
  try {
    templates.value = await listCustomTemplates()
    listState.value = 'ready'
  } catch (e) {
    if (e.unauthorized) return goToLogin()
    listState.value = 'error'
  }
}

// ---------- Bingkai bawaan (web/public/templates, hanya dilihat) ----------

const builtIn = ref([])
const builtInState = ref('loading') // loading | ready | error

// Dikelompokkan per desain: varian (mis. 6 foto dan 2 foto) dari desain yang sama tampil berdampingan.
const builtInGroups = computed(() => {
  const groups = new Map()
  for (const t of builtIn.value) {
    const g = t.group || t.id
    if (!groups.has(g)) groups.set(g, { id: g, name: t.name, items: [] })
    groups.get(g).items.push(t)
  }
  for (const g of groups.values()) g.items.sort((a, b) => b.slots.length - a.slots.length)
  return [...groups.values()]
})

async function loadBuiltIn() {
  builtInState.value = 'loading'
  try {
    builtIn.value = (await loadTemplateList()).filter((t) => !t.custom)
    builtInState.value = 'ready'
  } catch (e) {
    console.error(e)
    builtInState.value = 'error'
  }
}

// ---------- PNG baru ----------

async function openFile(file) {
  if (!file || busy.value) return
  busy.value = true
  notice.value = ''
  try {
    const source = await loadSourceFile(file)
    pending.value = { source, detection: detectHoles(source.pixels) }
    screen.value = 'choose'
    await nextTick()
    drawChoosePreview()
  } catch (e) {
    notice.value = e.message
  } finally {
    busy.value = false
  }
}

function onDrop(e) {
  dragOver.value = false
  openFile(e.dataTransfer.files[0])
}

function onPick(e) {
  openFile(e.target.files[0])
  e.target.value = ''
}

/** Thumbnail PNG asli dengan kotak hasil deteksi otomatis. */
function drawChoosePreview() {
  const c = chooseCanvas.value
  const p = pending.value
  if (!c || !p) return
  const { canvas } = p.source
  const scale = Math.min(320 / canvas.width, 420 / canvas.height)
  c.width = Math.round(canvas.width * scale)
  c.height = Math.round(canvas.height * scale)
  const ctx = c.getContext('2d')
  ctx.drawImage(canvas, 0, 0, c.width, c.height)
  p.detection.slots.forEach((s, i) => {
    ctx.fillStyle = i < MAX_SLOTS ? 'rgba(201,164,92,.45)' : 'rgba(255,138,128,.45)'
    ctx.fillRect(s.x * scale, s.y * scale, s.w * scale, s.h * scale)
    ctx.strokeStyle = '#c9a45c'
    ctx.lineWidth = 2
    ctx.strokeRect(s.x * scale + 1, s.y * scale + 1, s.w * scale - 2, s.h * scale - 2)
    ctx.fillStyle = '#fff'
    ctx.font = `700 ${Math.max(12, Math.min(28, (s.h * scale) / 3))}px system-ui, sans-serif`
    ctx.textAlign = 'center'
    ctx.textBaseline = 'middle'
    ctx.fillText(String(i + 1), (s.x + s.w / 2) * scale, (s.y + s.h / 2) * scale)
  })
}

function startNew(mode) {
  const { source } = pending.value
  editing.value = {
    source,
    initial: { id: null, name: nameFromFile(source.fileName), active: true, mode, slots: [] },
  }
  pending.value = null
  screen.value = 'edit'
}

// ---------- Template tersimpan ----------

async function edit(t) {
  if (busy.value) return
  busy.value = true
  notice.value = ''
  try {
    const source = await loadSourceUrl(customTemplateSourceUrl(t), `${t.name}.png`)
    editing.value = { source, initial: { id: t.id, name: t.name, active: t.active, mode: t.mode, slots: t.slots } }
    screen.value = 'edit'
  } catch {
    notice.value = 'PNG asli bingkai ini gagal dimuat.'
  } finally {
    busy.value = false
  }
}

async function toggleActive(t) {
  try {
    const updated = await setCustomTemplateActive(t.id, !t.active)
    templates.value = templates.value.map((x) => (x.id === t.id ? updated : x))
  } catch {
    notice.value = 'Gagal mengubah status bingkai.'
  }
}

async function remove(t) {
  if (!confirm(`Hapus bingkai "${t.name}" secara permanen?\nFoto tamu yang sudah jadi tidak terpengaruh.`)) return
  try {
    await deleteCustomTemplate(t.id)
    templates.value = templates.value.filter((x) => x.id !== t.id)
  } catch {
    notice.value = 'Gagal menghapus bingkai.'
  }
}

function onSaved(saved) {
  const i = templates.value.findIndex((t) => t.id === saved.id)
  if (i >= 0) templates.value[i] = saved
  else templates.value.push(saved)
}

function backToList() {
  editing.value = null
  pending.value = null
  screen.value = 'list'
  loadList()
}

onMounted(() => {
  loadList()
  loadBuiltIn()
})
</script>

<template>
  <FrameEditor v-if="screen === 'edit' && editing" :source="editing.source" :initial="editing.initial" @saved="onSaved" @close="backToList" />

  <div v-else class="page">
    <header class="top">
      <div>
        <p class="eyebrow">Photobox · Designer</p>
        <h1>{{ screen === 'choose' ? 'Tentukan lubang foto' : 'Desain Bingkai' }}</h1>
      </div>
      <a class="btn small ghost" href="/monitor">Monitor</a>
      <a class="btn small ghost" href="/">Buka Photobox</a>
    </header>

    <p v-if="notice" class="banner" @click="notice = ''">{{ notice }} <span class="close">✕</span></p>

    <!-- ========== Pilih mode untuk PNG baru ========== -->
    <section v-if="screen === 'choose' && pending" class="choose">
      <div class="preview surface">
        <canvas ref="chooseCanvas"></canvas>
        <p class="muted small">{{ pending.source.fileName }} · {{ pending.source.canvas.width }} × {{ pending.source.canvas.height }} px</p>
      </div>
      <div class="options">
        <button class="option surface" :disabled="!pending.detection.slots.length" @click="startNew('auto')">
          <span class="tag">Disarankan untuk desain Canva</span>
          <strong>Otomatis</strong>
          <span>Sistem mencari <b>kotak hitam pekat</b> di desain, lalu menjadikannya lubang foto (transparan).</span>
          <span v-if="pending.detection.slots.length" class="result ok">
            ✓ {{ pending.detection.slots.length }} kotak hitam ditemukan (ditandai emas di gambar)
            <template v-if="pending.detection.slots.length > MAX_SLOTS"> · maksimal {{ MAX_SLOTS }} dipakai</template>
          </span>
          <span v-else class="result bad">Tidak ada kotak hitam pekat yang ditemukan. Pakai "Atur sendiri".</span>
        </button>
        <button class="option surface" @click="startNew('manual')">
          <strong>Atur sendiri</strong>
          <span>Gambar dan atur sendiri tempat foto dengan alat seperti Photoshop: kotak, tongkat ajaib, pindah, ubah ukuran, snap, dan zoom.</span>
          <span class="result muted">Cocok jika lubang foto belum ditandai, atau ingin posisi yang berbeda.</span>
        </button>
        <p v-if="pending.detection.notes.length" class="notes">
          <span v-for="n in pending.detection.notes" :key="n">{{ n }}</span>
        </p>
        <button class="btn small ghost" @click="backToList">Batal</button>
      </div>
    </section>

    <!-- ========== Daftar bingkai ========== -->
    <template v-else>
      <div class="grid">
        <label
          class="card drop"
          :class="{ over: dragOver, busy }"
          @dragover.prevent="dragOver = true"
          @dragleave="dragOver = false"
          @drop.prevent="onDrop"
        >
          <input ref="fileInput" type="file" accept="image/png,image/jpeg" hidden @change="onPick" />
          <span class="plus">{{ busy ? '' : '+' }}<span v-if="busy" class="spinner"></span></span>
          <strong>Bingkai baru</strong>
          <span class="muted small">Klik atau seret file PNG dari Canva ke sini</span>
        </label>

        <article v-for="t in templates" :key="t.id" class="card">
          <div class="thumb frame-bg"><img :src="customTemplateFrameUrl(t)" :alt="t.name" loading="lazy" /></div>
          <div class="info">
            <strong>{{ t.name }}</strong>
            <span class="muted small">
              {{ t.slots.length }} foto · {{ t.width }}×{{ t.height }} · {{ t.mode === 'auto' ? 'otomatis' : 'atur sendiri' }}
            </span>
            <span class="muted small">Diubah {{ dateFmt.format(new Date(t.updatedAt)) }}</span>
          </div>
          <label class="toggle" :title="t.active ? 'Tampil di photobox dan editor tamu' : 'Disembunyikan dari tamu'">
            <input type="checkbox" :checked="t.active" @change="toggleActive(t)" />
            <span>{{ t.active ? 'Tampil di photobox' : 'Disembunyikan' }}</span>
          </label>
          <div class="actions">
            <button class="btn small" :disabled="busy" @click="edit(t)">Edit</button>
            <button class="btn small danger" @click="remove(t)">Hapus</button>
          </div>
        </article>
      </div>

      <p v-if="listState === 'loading'" class="muted"><span class="spinner"></span> Memuat bingkai…</p>
      <p v-else-if="listState === 'error'" class="muted">
        Daftar bingkai gagal dimuat. <button class="link" @click="loadList">Coba lagi</button>
      </p>

      <section class="built-in">
        <h2>
          Bingkai bawaan
          <span v-if="builtInState === 'ready'" class="muted small">
            {{ builtInGroups.length }} desain · {{ builtIn.length }} bingkai · selalu tampil di photobox
          </span>
        </h2>
        <p v-if="builtInState === 'loading'" class="muted"><span class="spinner"></span> Memuat bingkai bawaan…</p>
        <p v-else-if="builtInState === 'error'" class="muted">
          Bingkai bawaan gagal dimuat. <button class="link" @click="loadBuiltIn">Coba lagi</button>
        </p>
        <p v-else-if="!builtIn.length" class="muted">Belum ada bingkai bawaan.</p>
        <div v-else class="grid">
          <article v-for="g in builtInGroups" :key="g.id" class="card">
            <div class="variants">
              <a
                v-for="t in g.items"
                :key="t.id"
                class="variant"
                :href="t.frame"
                target="_blank"
                rel="noopener"
                :title="`${t.name} · ${t.width}×${t.height}`"
              >
                <div class="thumb frame-bg"><img :src="t.frame" :alt="t.name" loading="lazy" /></div>
                <span class="muted small">{{ t.slots.length }} foto</span>
              </a>
            </div>
            <div class="info">
              <strong>{{ g.name }}</strong>
              <span class="muted small">{{ g.items[0].width }}×{{ g.items[0].height }} · bawaan</span>
            </div>
          </article>
        </div>
      </section>

      <section class="guide surface">
        <h2>Cara menyiapkan desain di Canva</h2>
        <ol>
          <li>Buat desain ukuran <b>1200 × 1800 px</b> (cetak 4R, grid) atau <b>600 × 1800 px</b> (strip).</li>
          <li>Tandai setiap tempat foto dengan <b>kotak hitam pekat</b> (warna <code>#000000</code>), maksimal {{ MAX_SLOTS }} kotak.
            Rasio <b>16:9</b> (mis. 528 × 297) paling pas dengan foto kamera.</li>
          <li>Jangan pakai warna hitam pekat untuk area besar lain di desain. Tulisan hitam kecil tidak masalah.</li>
          <li>Unduh sebagai <b>PNG</b>, lalu unggah di sini dan pilih <b>Otomatis</b>. Hasilnya bisa diperhalus dengan <b>Atur sendiri</b>.</li>
          <li>Setelah disimpan dengan "Tampil di photobox", bingkai muncul di beranda photobox setelah sesi berikutnya selesai,
            juga di editor tamu.</li>
        </ol>
        <p class="muted small">
          Bingkai bawaan (folder <code>web/public/templates/</code>) hanya bisa dilihat di sini. PNG asli dari Canva ada di
          <code>tools/template-originals/</code>; unggah lewat "Bingkai baru" jika ingin mengubahnya.
        </p>
      </section>
    </template>
  </div>
</template>

<style scoped>
/* Halaman ini bukan kiosk: boleh scroll dan teks bisa dipilih. */
.page {
  height: 100%;
  overflow-y: auto;
  padding: 28px clamp(16px, 4vw, 48px) 48px;
  user-select: text;
  -webkit-user-select: text;
}

.top {
  display: flex;
  align-items: flex-end;
  gap: 12px;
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

.banner {
  margin: 0 0 16px;
  padding: 12px 16px;
  border-radius: 12px;
  background: rgba(163, 58, 55, 0.18);
  border: 1px solid rgba(163, 58, 55, 0.5);
  cursor: pointer;
}

.banner .close {
  float: right;
  opacity: 0.6;
}

.muted {
  color: var(--text-muted);
}

.small {
  font-size: 0.85rem;
}

.link {
  border: none;
  background: none;
  color: var(--gold);
  font-weight: 600;
  padding: 0;
}

.grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(230px, 1fr));
  gap: 16px;
  margin-bottom: 24px;
}

.card {
  display: flex;
  flex-direction: column;
  gap: 10px;
  padding: 12px;
  border-radius: var(--radius);
  background: var(--surface);
  border: 1px solid var(--line);
}

.drop {
  align-items: center;
  justify-content: center;
  min-height: 300px;
  border: 2px dashed var(--line-strong);
  text-align: center;
  cursor: pointer;
}

.drop:hover,
.drop.over {
  border-color: var(--gold);
  background: var(--gold-soft);
}

.drop.busy {
  pointer-events: none;
  opacity: 0.7;
}

.plus {
  display: grid;
  place-items: center;
  width: 56px;
  height: 56px;
  border-radius: 50%;
  background: var(--gold-soft);
  color: var(--gold);
  font-size: 2rem;
  line-height: 1;
}

.thumb {
  display: grid;
  place-items: center;
  height: 260px;
  border-radius: 10px;
  overflow: hidden;
}

.thumb img {
  max-width: 100%;
  max-height: 100%;
}

.info {
  display: grid;
  gap: 2px;
}

.built-in {
  margin-bottom: 24px;
}

.built-in h2 {
  display: flex;
  align-items: baseline;
  flex-wrap: wrap;
  gap: 4px 12px;
  margin: 8px 0 14px;
  font-size: 1.2rem;
}

.built-in h2 .small {
  font-weight: 400;
}

.variants {
  display: flex;
  gap: 10px;
}

.variant {
  flex: 1;
  min-width: 0;
  display: grid;
  justify-items: center;
  gap: 6px;
  text-decoration: none;
}

.variant .thumb {
  display: block;
  width: 100%;
}

.variant .thumb img {
  display: block;
  width: 100%;
  height: 100%;
  object-fit: contain;
}

.variant:hover .small {
  color: var(--gold);
}

.toggle {
  display: flex;
  align-items: center;
  gap: 8px;
  font-size: 0.9rem;
  cursor: pointer;
}

.toggle input {
  width: 18px;
  height: 18px;
  accent-color: var(--gold);
}

.actions {
  display: flex;
  gap: 8px;
}

.actions .btn {
  flex: 1;
}

.choose {
  display: flex;
  gap: 24px;
  align-items: flex-start;
  flex-wrap: wrap;
}

.preview {
  padding: 16px;
  display: grid;
  justify-items: center;
  gap: 10px;
}

.preview canvas {
  display: block;
  border-radius: 6px;
  background: #555;
}

.preview p {
  margin: 0;
}

.options {
  flex: 1;
  min-width: 300px;
  max-width: 560px;
  display: grid;
  gap: 14px;
  justify-items: start;
}

.option {
  display: grid;
  gap: 8px;
  width: 100%;
  padding: 20px 22px;
  text-align: left;
  color: var(--text);
  line-height: 1.5;
}

.option:hover:not(:disabled) {
  border-color: var(--gold);
}

.option:disabled {
  opacity: 0.55;
  cursor: default;
}

.option strong {
  font-size: 1.3rem;
}

.tag {
  justify-self: start;
  padding: 3px 10px;
  border-radius: 99px;
  background: var(--gold-soft);
  color: var(--gold);
  font-size: 0.75rem;
  font-weight: 700;
}

.result {
  font-size: 0.9rem;
  font-weight: 600;
}

.ok {
  color: #7fd19a;
}

.bad {
  color: #ff8a80;
}

.notes {
  display: grid;
  gap: 4px;
  margin: 0;
  color: #ffd479;
  font-size: 0.85rem;
}

.guide {
  padding: 20px 24px;
  max-width: 860px;
  line-height: 1.6;
}

.guide h2 {
  margin: 0 0 8px;
  font-size: 1.1rem;
}

.guide ol {
  margin: 0 0 10px;
  padding-left: 20px;
}

code {
  padding: 1px 6px;
  border-radius: 4px;
  background: var(--bg);
}
</style>
