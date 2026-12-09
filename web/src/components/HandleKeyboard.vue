<script setup>
// Keyboard di layar untuk username Instagram (huruf kecil, angka, titik, garis bawah).
// Dipakai karena keyboard bawaan OS sering tidak muncul di Chrome mode kiosk.
const emit = defineEmits(['key', 'backspace'])

const rows = [
  ['1', '2', '3', '4', '5', '6', '7', '8', '9', '0'],
  ['q', 'w', 'e', 'r', 't', 'y', 'u', 'i', 'o', 'p'],
  ['a', 's', 'd', 'f', 'g', 'h', 'j', 'k', 'l'],
  ['z', 'x', 'c', 'v', 'b', 'n', 'm', '.', '_'],
]
</script>

<template>
  <div class="keyboard" @pointerdown.prevent>
    <div v-for="(row, r) in rows" :key="r" class="row">
      <button v-for="k in row" :key="k" class="key" type="button" @click="emit('key', k)">{{ k }}</button>
      <button v-if="r === rows.length - 1" class="key wide" type="button" aria-label="Hapus" @click="emit('backspace')">
        ⌫
      </button>
    </div>
  </div>
</template>

<style scoped>
.keyboard {
  display: flex;
  flex-direction: column;
  gap: 8px;
  width: 100%;
  user-select: none;
}

.row {
  display: flex;
  justify-content: center;
  gap: 8px;
}

.key {
  flex: 1 1 0;
  max-width: 76px;
  min-height: 60px;
  border-radius: 10px;
  border: 1px solid var(--line);
  background: var(--surface-2);
  font-size: 1.4rem;
  font-weight: 600;
  transition: background 0.1s, transform 0.08s;
}

.key:active {
  background: var(--gold-soft);
  transform: scale(0.96);
}

.key.wide {
  flex-grow: 1.6;
  max-width: 120px;
}

@media (max-width: 760px), (max-height: 700px) {
  .key {
    min-height: 48px;
    font-size: 1.15rem;
  }
}
</style>
