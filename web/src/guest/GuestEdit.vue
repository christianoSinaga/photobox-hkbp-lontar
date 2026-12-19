<script setup>
import { ref, shallowRef, onMounted } from 'vue'
import EditorScreen from '../components/EditorScreen.vue'
import { loadTemplates, loadImage } from '../lib/templates.js'
import { compose, downscale, toDataUrl } from '../lib/compose.js'
import { EVENT } from '../lib/event.js'
import { getGuestSession, saveGuestEdit, sessionIdFromLocation } from './api.js'

const PREVIEW_WIDTH = 1280

const sessionId = sessionIdFromLocation()
const sessionPage = sessionId ? `/s/${sessionId}` : '/'

// loading -> edit -> saving -> done | denied | error | save-error
const state = ref('loading')
const message = ref('')
const templates = ref([])
const fullShots = shallowRef([]) // foto asli resolusi penuh, dipakai saat menyusun hasil akhir
const previewShots = shallowRef([]) // salinan kecil untuk editor
const thumbs = ref([])
const editsLeft = ref(0)
const resultUrl = ref('')
let pending = null // hasil editor terakhir, untuk tombol Coba Lagi

async function load() {
  state.value = 'loading'
  message.value = ''
  if (!sessionId) {
    state.value = 'error'
    message.value = 'Link edit tidak valid.'
    return
  }
  try {
    const session = await getGuestSession(sessionId)
    if (!session.allowed) {
      state.value = 'denied'
      return
    }
    editsLeft.value = session.editsLeft
    const [loadedTemplates, images] = await Promise.all([
      // Hanya bingkai yang muat untuk jumlah foto sesi ini (hemat kuota HP tamu).
      loadTemplates({ maxSlots: session.photos.length }),
      Promise.all(session.photos.map((id) => loadImage(`/f/${id}`))),
    ])
    templates.value = loadedTemplates
    fullShots.value = images
    const previews = images.map((img) => downscale(img, PREVIEW_WIDTH))
    previewShots.value = previews
    thumbs.value = previews.map((c) => toDataUrl(c))
    state.value = 'edit'
  } catch (e) {
    console.error(e)
    state.value = 'error'
    message.value =
      e?.status === 404 ? 'Foto tidak ditemukan.' : 'Foto gagal dimuat. Periksa internet, lalu coba lagi.'
  }
}

function onSave(result) {
  pending = result
  save()
}

async function save() {
  state.value = 'saving'
  message.value = ''
  try {
    const shots = pending.assignment.map((i) => fullShots.value[i])
    const blob = await compose(pending.template, shots, { transforms: pending.transforms, filter: pending.filter })
    const res = await saveGuestEdit(sessionId, blob)
    editsLeft.value = res.editsLeft
    if (resultUrl.value) URL.revokeObjectURL(resultUrl.value)
    resultUrl.value = URL.createObjectURL(blob)
    state.value = 'done'
  } catch (e) {
    console.error(e)
    if (e?.status === 403) {
      state.value = 'denied'
      return
    }
    state.value = 'save-error'
    message.value =
      e?.kind === 'network' || e?.status >= 500 || e?.status === 408
        ? 'Koneksi bermasalah. Periksa internet, lalu coba lagi.'
        : 'Foto gagal disimpan. Silakan coba lagi.'
  }
}

onMounted(load)
</script>

<template>
  <div class="guest">
    <header class="topbar">
      <a class="back" :href="sessionPage">← Kembali</a>
      <span class="event">{{ EVENT.titleLines.join(' ') }}</span>
      <span v-if="state === 'edit'" class="left">Sisa simpan: {{ editsLeft }}</span>
    </header>

    <div v-if="state === 'edit'" class="editor-wrap">
      <EditorScreen :templates="templates" :shots="previewShots" :thumbs="thumbs" @save="onSave" />
    </div>

    <main v-else class="center">
      <template v-if="state === 'loading' || state === 'saving'">
        <span class="spinner big-spinner"></span>
        <p class="title">{{ state === 'loading' ? 'Memuat foto' : 'Menyimpan foto' }}</p>
      </template>

      <template v-else-if="state === 'done'">
        <p class="eyebrow">Tersimpan</p>
        <h1 class="title">Foto barumu sudah tersimpan</h1>
        <img class="result" :src="resultUrl" alt="Hasil edit" />
        <a class="btn big" :href="sessionPage">Lihat &amp; Download</a>
        <button v-if="editsLeft > 0" class="btn big ghost" @click="state = 'edit'">
          Edit Lagi ({{ editsLeft }}x lagi)
        </button>
        <p class="muted">Foto sebelumnya tetap tersimpan di halamanmu.</p>
      </template>

      <template v-else-if="state === 'denied'">
        <p class="eyebrow">Edit belum tersedia</p>
        <h1 class="title">Izin edit tidak aktif</h1>
        <p class="muted">Izin edit untuk foto ini belum diberikan atau jatahnya sudah habis. Minta panitia photobox jika ingin mengedit.</p>
        <a class="btn big" :href="sessionPage">Kembali ke Foto</a>
      </template>

      <template v-else>
        <p class="eyebrow">Ada masalah</p>
        <h1 class="title">{{ message }}</h1>
        <button v-if="state === 'save-error'" class="btn big" @click="save">Coba Lagi</button>
        <button v-if="state === 'save-error'" class="btn big ghost" @click="state = 'edit'">Kembali ke Editor</button>
        <button v-else class="btn big" @click="load">Coba Lagi</button>
        <a class="link" :href="sessionPage">Kembali ke halaman foto</a>
      </template>
    </main>
  </div>
</template>

<style scoped>
.guest {
  height: 100%;
  display: flex;
  flex-direction: column;
}

.topbar {
  display: flex;
  align-items: center;
  gap: 16px;
  padding: 12px 16px;
  border-bottom: 1px solid var(--line);
  font-size: 0.95rem;
}

.back {
  color: var(--text);
  text-decoration: none;
  font-weight: 600;
}

.event {
  flex: 1;
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
  color: var(--text-muted);
}

.left {
  color: var(--gold);
  font-weight: 600;
  white-space: nowrap;
}

.editor-wrap {
  flex: 1;
  min-height: 0;
}

.center {
  flex: 1;
  min-height: 0;
  overflow-y: auto;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: 16px;
  padding: 24px 20px;
  text-align: center;
}

.center .title {
  max-width: 520px;
}

.center p {
  margin: 0;
  max-width: 460px;
  line-height: 1.5;
}

.result {
  max-width: 100%;
  max-height: 50vh;
  border-radius: 10px;
  box-shadow: var(--shadow);
}

.center .btn {
  width: 100%;
  max-width: 420px;
  text-decoration: none;
}

.big-spinner {
  font-size: 3rem;
}

.link {
  color: var(--text-muted);
}
</style>
