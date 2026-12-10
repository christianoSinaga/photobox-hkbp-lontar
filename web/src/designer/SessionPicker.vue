<script setup>
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { formatCode, listSessionsFiltered } from '../lib/api.js'

const emit = defineEmits(['pick', 'close'])

const sessions = ref([])
const state = ref('loading') // loading | ready | error
const q = ref('')
const timeFmt = new Intl.DateTimeFormat('id-ID', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })

let searchTimer = 0
async function load() {
  state.value = 'loading'
  try {
    sessions.value = await listSessionsFiltered(48, q.value.replace(/\D/g, ''))
    state.value = 'ready'
  } catch {
    state.value = 'error'
  }
}

function onSearch() {
  clearTimeout(searchTimer)
  searchTimer = setTimeout(load, 250)
}

const onKey = (e) => e.key === 'Escape' && emit('close')
onMounted(() => {
  load()
  window.addEventListener('keydown', onKey)
})
onBeforeUnmount(() => {
  clearTimeout(searchTimer)
  window.removeEventListener('keydown', onKey)
})
</script>

<template>
  <div class="backdrop" @click.self="emit('close')">
    <div class="dialog" role="dialog" aria-modal="true" aria-label="Pilih foto dari sesi">
      <header>
        <h2>Pilih foto dari sesi</h2>
        <input v-model="q" class="search" inputmode="numeric" placeholder="Cari kode…" @input="onSearch" />
        <button class="close" aria-label="Tutup" @click="emit('close')">✕</button>
      </header>
      <p class="muted">Foto asli sesi yang dipilih dipakai untuk mengisi lubang di preview. Foto tidak ikut tersimpan ke bingkai.</p>
      <p v-if="state === 'loading'" class="muted"><span class="spinner"></span> Memuat…</p>
      <p v-else-if="state === 'error'" class="muted">Daftar sesi gagal dimuat. <button class="link" @click="load">Coba lagi</button></p>
      <p v-else-if="!sessions.length" class="muted">{{ q ? 'Tidak ada sesi dengan kode itu.' : 'Belum ada sesi foto. Gunakan "Dari komputer" untuk memakai foto sendiri.' }}</p>
      <div v-else class="grid">
        <button v-for="s in sessions" :key="s.id" class="item" @click="emit('pick', s)">
          <img :src="`/f/${s.main}`" alt="" loading="lazy" />
          <span class="meta">
            <b>{{ formatCode(s.code) || 'Tanpa kode' }}</b>
            <span>{{ s.photoCount }} foto · {{ timeFmt.format(new Date(s.createdAt)) }}</span>
          </span>
        </button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.backdrop {
  position: fixed;
  inset: 0;
  z-index: 20;
  display: grid;
  place-items: center;
  padding: 24px;
  background: rgba(0, 0, 0, 0.6);
}

.dialog {
  width: min(880px, 100%);
  max-height: 100%;
  overflow-y: auto;
  padding: 20px 22px 24px;
  border-radius: 16px;
  background: var(--surface);
  border: 1px solid var(--line-strong);
  box-shadow: var(--shadow);
  font-size: 14px;
}

header {
  display: flex;
  align-items: center;
  gap: 12px;
}

h2 {
  flex: 1;
  margin: 0;
  font-size: 18px;
}

.search {
  width: 150px;
  padding: 7px 10px;
  border-radius: 8px;
  border: 1px solid var(--line-strong);
  background: var(--bg);
  color: var(--text);
  font: inherit;
}

.close {
  width: 34px;
  height: 34px;
  border: none;
  border-radius: 8px;
  background: rgba(244, 241, 234, 0.06);
}

.muted {
  color: var(--text-muted);
  margin: 10px 0 14px;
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
  grid-template-columns: repeat(auto-fill, minmax(150px, 1fr));
  gap: 12px;
}

.item {
  display: grid;
  gap: 6px;
  padding: 6px;
  border-radius: 10px;
  border: 1px solid var(--line);
  background: var(--bg);
  text-align: left;
}

.item:hover {
  border-color: var(--gold);
}

.item img {
  width: 100%;
  aspect-ratio: 2 / 3;
  object-fit: contain;
  border-radius: 6px;
  background: #000;
}

.meta {
  display: grid;
  gap: 2px;
  padding: 0 2px 2px;
  font-size: 12px;
  color: var(--text-muted);
}

.meta b {
  color: var(--text);
  font-size: 14px;
  letter-spacing: 0.06em;
}
</style>
