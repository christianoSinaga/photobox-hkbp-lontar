<script setup>
import { computed, onBeforeUnmount, onMounted, reactive, ref, shallowRef, watch } from 'vue'
import {
  buildFrame,
  CAMERA_RATIO,
  checkTemplate,
  detectHoles,
  magicWand,
  MAX_SLOTS,
  sortReadingOrder,
} from './frameCut.js'
import { canvasToPng, loadSourceFile } from './source.js'
import { drawComposition } from '../lib/compose.js'
import { loadImage } from '../lib/templates.js'
import { getSessionDetail, listSessions, saveCustomTemplate } from '../lib/api.js'
import SessionPicker from './SessionPicker.vue'

const props = defineProps({
  /** { canvas, pixels, blob, fileName } dari source.js */
  source: { type: Object, required: true },
  /** { id (null = baru), name, active, mode: 'auto' | 'manual', slots } */
  initial: { type: Object, required: true },
})
const emit = defineEmits(['saved', 'close'])

const COLORS = ['#e6194b', '#3cb44b', '#4b7bff', '#f58231', '#b04cff', '#42d4f4', '#f032e6', '#bfef45']
const RATIOS = [
  { id: 'free', label: 'Bebas', value: null },
  { id: '16:9', label: '16:9 (kamera)', value: CAMERA_RATIO },
  { id: '4:3', label: '4:3', value: 4 / 3 },
  { id: '3:2', label: '3:2', value: 3 / 2 },
  { id: '1:1', label: '1:1', value: 1 },
  { id: '2:3', label: '2:3', value: 2 / 3 },
  { id: '3:4', label: '3:4', value: 3 / 4 },
  { id: '9:16', label: '9:16', value: 9 / 16 },
]
const TOOLS = [
  { id: 'move', key: 'V', label: 'Pilih & pindah', hint: 'Klik lubang untuk memilih, seret untuk memindah, tarik titik putih untuk mengubah ukuran. Alt+seret = duplikat.' },
  { id: 'rect', key: 'M', label: 'Kotak lubang', hint: 'Seret untuk menggambar lubang foto. Shift = persegi/rasio, Alt = dari tengah.', manual: true },
  { id: 'wand', key: 'W', label: 'Tongkat ajaib', hint: 'Klik di dalam kotak hitam: lubang langsung dibuat pas mengikuti kotaknya.', manual: true },
  { id: 'hand', key: 'H', label: 'Tangan', hint: 'Seret untuk menggeser tampilan. Bisa juga tahan Spasi.' },
  { id: 'zoom', key: 'Z', label: 'Zoom', hint: 'Klik untuk memperbesar, Alt+klik untuk memperkecil. Bisa juga Ctrl+scroll.' },
]
const HANDLE_CURSOR = {
  nw: 'nwse-resize', se: 'nwse-resize', ne: 'nesw-resize', sw: 'nesw-resize',
  n: 'ns-resize', s: 'ns-resize', e: 'ew-resize', w: 'ew-resize',
}
const MIN_SIZE = 8
const SNAP_PX = 6
const isMac = /Mac|iPhone|iPad/.test(navigator.platform)

// ---------- Data ----------

let uidSeq = 0
const makeSlot = (s, enabled = true) => ({
  uid: ++uidSeq,
  x: Math.round(s.x),
  y: Math.round(s.y),
  w: Math.round(s.w),
  h: Math.round(s.h),
  cut: s.cut ?? 'rect',
  radius: s.radius ?? 0,
  enabled,
})

const overlapRatio = (a, b) => {
  const w = Math.min(a.x + a.w, b.x + b.w) - Math.max(a.x, b.x)
  const h = Math.min(a.y + a.h, b.y + b.h) - Math.max(a.y, b.y)
  return w > 0 && h > 0 ? (w * h) / Math.min(a.w * a.h, b.w * b.h) : 0
}

const src = shallowRef(props.source)
let pendingSource = props.source.blob // PNG asli yang belum terkirim ke server
const W = computed(() => src.value.canvas.width)
const H = computed(() => src.value.canvas.height)
const detection = shallowRef(detectHoles(src.value.pixels))

const templateId = ref(props.initial.id)
const name = ref(props.initial.name)
const active = ref(props.initial.active)
const mode = ref(props.initial.mode)
const slots = ref(initialSlots())
const selectedUid = ref(null)

function autoSlots() {
  return detection.value.slots.map((s, i) => makeSlot(s, i < MAX_SLOTS))
}

function initialSlots() {
  const saved = props.initial.slots.map((s) => makeSlot(s))
  if (mode.value !== 'auto') return saved
  if (!props.initial.id) return autoSlots()
  // Template otomatis yang diedit ulang: lubang terdeteksi yang tidak dipakai tampil sebagai "tidak dipakai".
  const unused = detection.value.slots.filter((d) => !saved.some((s) => overlapRatio(s, d) > 0.5))
  return [...saved, ...unused.map((d) => makeSlot(d, false))]
}

const activeSlots = computed(() => slots.value.filter((s) => s.enabled))
const selected = computed(() => slots.value.find((s) => s.uid === selectedUid.value) ?? null)
const numberOf = (slot) => activeSlots.value.indexOf(slot) + 1
const colorOf = (slot) => (slot.enabled ? COLORS[(numberOf(slot) - 1) % COLORS.length] : '#8a948f')

// ---------- Riwayat (undo/redo) ----------

const snapshot = () =>
  JSON.stringify({ mode: mode.value, slots: slots.value.map(({ x, y, w, h, cut, radius, enabled, uid }) => ({ x, y, w, h, cut, radius, enabled, uid })) })
const history = [snapshot()]
let historyIndex = 0
const historyTick = ref(0) // memicu canUndo/canRedo
const canUndo = computed(() => historyTick.value >= 0 && historyIndex > 0)
const canRedo = computed(() => historyTick.value >= 0 && historyIndex < history.length - 1)

/** Catat keadaan sekarang sebagai satu langkah (dipanggil setelah satu perubahan selesai). */
function commit() {
  const snap = snapshot()
  if (snap === history[historyIndex]) return
  history.splice(historyIndex + 1)
  history.push(snap)
  if (history.length > 200) history.shift()
  historyIndex = history.length - 1
  historyTick.value++
}

function restore(snap) {
  const data = JSON.parse(snap)
  mode.value = data.mode
  slots.value = data.slots.map((s) => ({ ...s }))
  if (!slots.value.some((s) => s.uid === selectedUid.value)) selectedUid.value = null
  if (mode.value === 'auto' && !TOOL_IN_AUTO.has(tool.value)) tool.value = 'move'
  historyTick.value++
}

function undo() {
  if (historyIndex > 0) restore(history[--historyIndex])
}
function redo() {
  if (historyIndex < history.length - 1) restore(history[++historyIndex])
}

// Perubahan yang belum disimpan (untuk peringatan sebelum keluar).
const savedState = ref(props.initial.id ? stateKey() : null)
function stateKey() {
  return JSON.stringify([name.value.trim(), active.value, mode.value, activeSlots.value.map(({ x, y, w, h, cut, radius }) => [x, y, w, h, cut, radius])])
}
const dirty = computed(() => historyTick.value >= 0 && (savedState.value === null || stateKey() !== savedState.value || !!pendingSource))

// ---------- Alat & tampilan ----------

const TOOL_IN_AUTO = new Set(['move', 'hand', 'zoom'])
const tool = ref('move')
const spaceDown = ref(false)
const view = ref('preview') // preview | frame | source
const ratioId = ref('free')
const ratio = computed(() => RATIOS.find((r) => r.id === ratioId.value)?.value ?? null)
const snapOn = ref(true)
const showOutlines = ref(true)
const toast = ref('')
let toastTimer = 0
function say(message) {
  toast.value = message
  clearTimeout(toastTimer)
  toastTimer = setTimeout(() => (toast.value = ''), 3500)
}
const currentTool = computed(() => TOOLS.find((t) => t.id === tool.value))
const toolDisabled = (t) => mode.value === 'auto' && !TOOL_IN_AUTO.has(t.id)

function pickTool(id) {
  const t = TOOLS.find((x) => x.id === id)
  if (!t) return
  if (toolDisabled(t)) {
    say('Pilih "Atur sendiri" dulu untuk menggambar lubang.')
    return
  }
  tool.value = id
}

// ---------- Mode ----------

function setMode(next) {
  if (next === mode.value) return
  if (next === 'manual') {
    slots.value = slots.value.filter((s) => s.enabled)
    mode.value = 'manual'
    say('Sekarang kamu bisa memindah, mengubah ukuran, dan menggambar lubang sendiri.')
  } else {
    if (!detection.value.slots.length) {
      say('Tidak ada kotak hitam pekat di gambar ini, jadi mode otomatis tidak bisa dipakai.')
      return
    }
    if (slots.value.length && !confirm('Lubang yang sudah diatur akan diganti hasil deteksi otomatis. Lanjutkan?')) return
    slots.value = autoSlots()
    mode.value = 'auto'
    selectedUid.value = null
    if (!TOOL_IN_AUTO.has(tool.value)) tool.value = 'move'
  }
  commit()
}

// ---------- Bingkai jadi & preview ----------

const frameCanvas = shallowRef(null)
const checks = shallowRef({ problems: [], notes: [] })
const compCanvas = document.createElement('canvas')
let frameDirty = true
let compDirty = true
let lastBuild = 0

const geometryKey = computed(() =>
  activeSlots.value.map((s) => `${s.x},${s.y},${s.w},${s.h},${s.cut},${s.radius}`).join('|'),
)
watch([src, geometryKey], () => {
  frameDirty = true
  schedule()
})

function rebuildFrame() {
  frameCanvas.value = buildFrame(src.value.pixels, activeSlots.value)
  frameDirty = false
  compDirty = true
  if (!drag) checks.value = checkTemplate(frameCanvas.value, activeSlots.value)
}

const photos = shallowRef([]) // [{ src, img }]
const photoShift = ref(0)
const photoSource = ref('')
watch([photos, photoShift], () => {
  compDirty = true
  schedule()
})

function rebuildComp() {
  compCanvas.width = W.value
  compCanvas.height = H.value
  const list = photos.value
  const shots = activeSlots.value.map((_, i) => (list.length ? list[(i + photoShift.value) % list.length].img : null))
  drawComposition(
    compCanvas.getContext('2d'),
    { width: W.value, height: H.value, slots: activeSlots.value, frameImage: frameCanvas.value },
    shots,
    { placeholder: true },
  )
  compDirty = false
}

// ---------- Kanvas kerja (zoom/geser) ----------

const stageEl = ref(null)
const canvasEl = ref(null)
const cam = reactive({ scale: 1, ox: 0, oy: 0 })
const zoomPercent = computed(() => Math.round(cam.scale * 100))
let cssW = 0
let cssH = 0
let dpr = 1
let fitted = false
let resizeObserver = null

function fit() {
  const pad = 32
  const statusBar = 56 // bar tampilan/zoom di bawah kanvas
  cam.scale = Math.min((cssW - pad * 2) / W.value, (cssH - pad * 2 - statusBar) / H.value)
  cam.ox = (cssW - W.value * cam.scale) / 2
  cam.oy = (cssH - statusBar - H.value * cam.scale) / 2
  schedule()
}

function zoomAt(px, py, factor) {
  const next = Math.min(16, Math.max(0.05, cam.scale * factor))
  cam.ox = px - ((px - cam.ox) * next) / cam.scale
  cam.oy = py - ((py - cam.oy) * next) / cam.scale
  cam.scale = next
  schedule()
}
const zoomCenter = (factor) => zoomAt(cssW / 2, cssH / 2, factor)
function actualSize() {
  zoomAt(cssW / 2, cssH / 2, 1 / cam.scale)
}

const toImage = (px, py) => ({ x: (px - cam.ox) / cam.scale, y: (py - cam.oy) / cam.scale })
const toScreen = (r) => ({ x: cam.ox + r.x * cam.scale, y: cam.oy + r.y * cam.scale, w: r.w * cam.scale, h: r.h * cam.scale })

let raf = 0
function schedule() {
  if (!raf) raf = requestAnimationFrame(render)
}

function render() {
  raf = 0
  if (frameDirty) {
    // Saat menyeret, bingkai dibuat ulang paling sering ~10x per detik supaya tetap ringan.
    const now = performance.now()
    if (!drag || now - lastBuild > 90) {
      rebuildFrame()
      lastBuild = now
    } else schedule()
  }
  if (compDirty && frameCanvas.value && view.value === 'preview') rebuildComp()
  draw()
}

let checker = null
function checkerPattern(ctx) {
  if (checker) return checker
  const c = document.createElement('canvas')
  c.width = c.height = 16
  const g = c.getContext('2d')
  g.fillStyle = '#d9dcda'
  g.fillRect(0, 0, 16, 16)
  g.fillStyle = '#b5bab7'
  g.fillRect(0, 0, 8, 8)
  g.fillRect(8, 8, 8, 8)
  checker = ctx.createPattern(c, 'repeat')
  return checker
}

function handlePoints(r) {
  const { x, y, w, h } = r
  return {
    nw: [x, y], n: [x + w / 2, y], ne: [x + w, y], e: [x + w, y + h / 2],
    se: [x + w, y + h], s: [x + w / 2, y + h], sw: [x, y + h], w: [x, y + h / 2],
  }
}

function roundRectPath(ctx, x, y, w, h, r) {
  ctx.beginPath()
  ctx.roundRect(x, y, w, h, r)
}

function draw() {
  const c = canvasEl.value
  if (!c || !cssW) return
  const ctx = c.getContext('2d')
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0)
  ctx.fillStyle = '#070c0a'
  ctx.fillRect(0, 0, cssW, cssH)

  const img = toScreen({ x: 0, y: 0, w: W.value, h: H.value })
  ctx.save()
  ctx.beginPath()
  ctx.rect(img.x, img.y, img.w, img.h)
  ctx.clip()
  ctx.fillStyle = checkerPattern(ctx)
  ctx.fillRect(img.x, img.y, img.w, img.h)
  // Diperbesar banyak: tampilkan piksel tajam seperti Photoshop.
  ctx.imageSmoothingEnabled = cam.scale < 2
  ctx.imageSmoothingQuality = 'high'
  const layer =
    view.value === 'source' ? src.value.canvas : view.value === 'frame' || compDirty ? frameCanvas.value : compCanvas
  if (layer) ctx.drawImage(layer, img.x, img.y, img.w, img.h)
  ctx.restore()
  ctx.strokeStyle = 'rgba(244,241,234,.28)'
  ctx.lineWidth = 1
  ctx.strokeRect(Math.round(img.x) - 0.5, Math.round(img.y) - 0.5, Math.round(img.w) + 1, Math.round(img.h) + 1)

  // Lubang foto
  const font = '600 12px "Plus Jakarta Sans", system-ui, sans-serif'
  for (const slot of slots.value) {
    const isSel = slot.uid === selectedUid.value
    const isHover = slot.uid === hoverUid && !isSel
    if (!showOutlines.value && !isSel && !isHover && slot.enabled) continue
    const r = toScreen(slot)
    const color = colorOf(slot)
    if (isHover || !slot.enabled) {
      ctx.fillStyle = slot.enabled ? `${color}22` : 'rgba(0,0,0,.35)'
      ctx.fillRect(r.x, r.y, r.w, r.h)
    }
    ctx.setLineDash(slot.enabled ? [] : [6, 5])
    ctx.lineWidth = isSel ? 2 : 1.5
    ctx.strokeStyle = color
    if (slot.cut === 'rect' && slot.radius > 0) {
      roundRectPath(ctx, r.x, r.y, r.w, r.h, slot.radius * cam.scale)
      ctx.stroke()
    } else ctx.strokeRect(r.x + 0.5, r.y + 0.5, r.w - 1, r.h - 1)
    ctx.setLineDash([])

    const label = slot.enabled ? String(numberOf(slot)) : 'Tidak dipakai'
    ctx.font = font
    const tw = ctx.measureText(label).width
    const bw = Math.max(22, tw + 12)
    ctx.fillStyle = color
    roundRectPath(ctx, r.x + 6, r.y + 6, bw, 22, 6)
    ctx.fill()
    ctx.fillStyle = '#fff'
    ctx.textAlign = 'center'
    ctx.textBaseline = 'middle'
    ctx.fillText(label, r.x + 6 + bw / 2, r.y + 17.5)
  }

  // Titik ubah ukuran dan label ukuran untuk lubang terpilih
  const sel = selected.value
  if (sel) {
    const r = toScreen(sel)
    if (mode.value === 'manual') {
      for (const [, [hx, hy]] of Object.entries(handlePoints(r))) {
        ctx.fillStyle = '#fff'
        ctx.strokeStyle = '#111'
        ctx.lineWidth = 1
        ctx.fillRect(hx - 4.5, hy - 4.5, 9, 9)
        ctx.strokeRect(hx - 4.5, hy - 4.5, 9, 9)
      }
    }
    const text = `${sel.w} × ${sel.h}`
    ctx.font = font
    const tw = ctx.measureText(text).width + 16
    const ly = Math.min(r.y + r.h + 10, cssH - 30)
    ctx.fillStyle = 'rgba(7,12,10,.88)'
    roundRectPath(ctx, r.x + r.w / 2 - tw / 2, ly, tw, 22, 6)
    ctx.fill()
    ctx.fillStyle = '#f4f1ea'
    ctx.textAlign = 'center'
    ctx.textBaseline = 'middle'
    ctx.fillText(text, r.x + r.w / 2, ly + 11.5)
  }

  // Kotak yang sedang digambar (alat Kotak)
  if (drag?.type === 'create' && drag.rect) {
    const r = toScreen(drag.rect)
    ctx.lineWidth = 1
    ctx.strokeStyle = '#fff'
    ctx.strokeRect(r.x + 0.5, r.y + 0.5, r.w, r.h)
    ctx.setLineDash([5, 4])
    ctx.strokeStyle = '#000'
    ctx.strokeRect(r.x + 0.5, r.y + 0.5, r.w, r.h)
    ctx.setLineDash([])
    const text = `${drag.rect.w} × ${drag.rect.h}`
    ctx.font = font
    const tw = ctx.measureText(text).width + 16
    ctx.fillStyle = 'rgba(7,12,10,.88)'
    roundRectPath(ctx, r.x + r.w + 8, r.y + r.h + 8, tw, 22, 6)
    ctx.fill()
    ctx.fillStyle = '#f4f1ea'
    ctx.textAlign = 'center'
    ctx.textBaseline = 'middle'
    ctx.fillText(text, r.x + r.w + 8 + tw / 2, r.y + r.h + 19.5)
  }

  // Garis bantu snap
  if (drag && (guides.x.length || guides.y.length)) {
    ctx.strokeStyle = '#ff3df5'
    ctx.lineWidth = 1
    for (const gx of guides.x) {
      const sx = Math.round(cam.ox + gx * cam.scale) + 0.5
      ctx.beginPath()
      ctx.moveTo(sx, img.y - 12)
      ctx.lineTo(sx, img.y + img.h + 12)
      ctx.stroke()
    }
    for (const gy of guides.y) {
      const sy = Math.round(cam.oy + gy * cam.scale) + 0.5
      ctx.beginPath()
      ctx.moveTo(img.x - 12, sy)
      ctx.lineTo(img.x + img.w + 12, sy)
      ctx.stroke()
    }
  }
}

// ---------- Snap ----------

const guides = { x: [], y: [] }

function snapTargets(excludeUid) {
  const xs = [0, W.value / 2, W.value]
  const ys = [0, H.value / 2, H.value]
  for (const s of activeSlots.value) {
    if (s.uid === excludeUid) continue
    xs.push(s.x, s.x + s.w / 2, s.x + s.w)
    ys.push(s.y, s.y + s.h / 2, s.y + s.h)
  }
  // Tepi kotak hitam dari Canva juga jadi titik snap.
  for (const d of detection.value.slots) {
    xs.push(d.x, d.x + d.w)
    ys.push(d.y, d.y + d.h)
  }
  return { xs, ys }
}

/** Geser terkecil supaya salah satu nilai menempel ke target terdekat (dalam jarak SNAP_PX layar). */
function snapValue(values, targets) {
  const limit = SNAP_PX / cam.scale
  let best = null
  for (const v of values)
    for (const t of targets) {
      const d = t - v
      if (Math.abs(d) <= limit && (!best || Math.abs(d) < Math.abs(best.delta))) best = { delta: d, target: t }
    }
  return best
}

// ---------- Interaksi pointer ----------

let drag = null
let hoverUid = null
const cursor = ref('default')
const pointerInfo = ref(null) // koordinat gambar di bawah kursor

function localPoint(e) {
  const r = canvasEl.value.getBoundingClientRect()
  return { x: e.clientX - r.left, y: e.clientY - r.top }
}

function hitHandle(pt) {
  if (!selected.value || mode.value !== 'manual') return null
  const pts = handlePoints(toScreen(selected.value))
  for (const [name, [hx, hy]] of Object.entries(pts)) if (Math.abs(pt.x - hx) <= 7 && Math.abs(pt.y - hy) <= 7) return name
  return null
}

function hitSlot(p) {
  for (let i = slots.value.length - 1; i >= 0; i--) {
    const s = slots.value[i]
    if (p.x >= s.x && p.x <= s.x + s.w && p.y >= s.y && p.y <= s.y + s.h) return s
  }
  return null
}

const effectiveTool = () => (spaceDown.value ? 'hand' : tool.value)

function onPointerDown(e) {
  if (e.button === 2) return
  // Lepas fokus dari kolom isian supaya pintasan keyboard langsung berlaku di kanvas.
  if (document.activeElement instanceof HTMLElement) document.activeElement.blur()
  canvasEl.value.setPointerCapture(e.pointerId)
  const pt = localPoint(e)
  const p = toImage(pt.x, pt.y)
  const t = effectiveTool()

  if (e.button === 1 || t === 'hand') {
    drag = { type: 'pan', start: pt, ox: cam.ox, oy: cam.oy }
    cursor.value = 'grabbing'
    return
  }
  if (t === 'zoom') {
    zoomAt(pt.x, pt.y, e.altKey ? 1 / 1.6 : 1.6)
    return
  }
  if (t === 'wand') {
    wandAt(p)
    return
  }

  const handle = hitHandle(pt)
  if (handle) {
    drag = { type: 'resize', handle, start: p, orig: { ...selected.value }, slot: selected.value }
    return
  }

  if (t === 'rect') {
    const s = snapOn.value && !e.ctrlKey ? snapPoint(p, null) : p
    drag = { type: 'create', start: clampPoint(s), rect: null }
    return
  }

  // Alat Pilih & pindah
  let slot = hitSlot(p)
  selectedUid.value = slot?.uid ?? null
  if (!slot || mode.value !== 'manual') return
  if (e.altKey) {
    if (slots.value.length >= MAX_SLOTS) {
      say(`Maksimal ${MAX_SLOTS} lubang foto.`)
      return
    }
    slots.value.push(makeSlot(slot))
    // Pakai versi reaktif dari array (bukan objek mentah) supaya perubahan saat menyeret ikut tergambar.
    slot = slots.value.at(-1)
    selectedUid.value = slot.uid
  }
  drag = { type: 'move', start: p, orig: { ...slot }, slot }
}

function clampPoint(p) {
  return { x: Math.min(W.value, Math.max(0, p.x)), y: Math.min(H.value, Math.max(0, p.y)) }
}

function snapPoint(p, excludeUid) {
  const { xs, ys } = snapTargets(excludeUid)
  const sx = snapValue([p.x], xs)
  const sy = snapValue([p.y], ys)
  guides.x = sx ? [sx.target] : []
  guides.y = sy ? [sy.target] : []
  return { x: p.x + (sx?.delta ?? 0), y: p.y + (sy?.delta ?? 0) }
}

function onPointerMove(e) {
  const pt = localPoint(e)
  const p = toImage(pt.x, pt.y)
  pointerInfo.value = p.x >= 0 && p.y >= 0 && p.x <= W.value && p.y <= H.value ? { x: Math.floor(p.x), y: Math.floor(p.y) } : null

  if (!drag) {
    updateHover(pt, p)
    return
  }
  const snapping = snapOn.value && !e.ctrlKey
  guides.x = []
  guides.y = []

  if (drag.type === 'pan') {
    cam.ox = drag.ox + pt.x - drag.start.x
    cam.oy = drag.oy + pt.y - drag.start.y
  } else if (drag.type === 'move') {
    let dx = p.x - drag.start.x
    let dy = p.y - drag.start.y
    if (e.shiftKey) Math.abs(dx) > Math.abs(dy) ? (dy = 0) : (dx = 0)
    const o = drag.orig
    let nx = o.x + dx
    let ny = o.y + dy
    if (snapping) {
      const { xs, ys } = snapTargets(drag.slot.uid)
      const sx = snapValue([nx, nx + o.w / 2, nx + o.w], xs)
      const sy = snapValue([ny, ny + o.h / 2, ny + o.h], ys)
      if (sx) (nx += sx.delta), (guides.x = [sx.target])
      if (sy) (ny += sy.delta), (guides.y = [sy.target])
    }
    drag.slot.x = Math.round(Math.min(W.value - o.w, Math.max(0, nx)))
    drag.slot.y = Math.round(Math.min(H.value - o.h, Math.max(0, ny)))
  } else if (drag.type === 'resize') {
    Object.assign(drag.slot, resizeRect(drag.orig, drag.handle, p.x - drag.start.x, p.y - drag.start.y, e, snapping))
  } else if (drag.type === 'create') {
    const cur = clampPoint(snapping ? snapPoint(p, null) : p)
    drag.rect = createRect(drag.start, cur, e)
  }
  schedule()
}

function updateHover(pt, p) {
  const t = effectiveTool()
  let next = null
  let cur = 'default'
  if (t === 'hand') cur = 'grab'
  else if (t === 'zoom') cur = 'zoom-in'
  else if (t === 'wand') cur = 'crosshair'
  else {
    const handle = hitHandle(pt)
    if (handle) cur = HANDLE_CURSOR[handle]
    else if (t === 'rect') cur = 'crosshair'
    else {
      const s = hitSlot(p)
      next = s?.uid ?? null
      cur = s && mode.value === 'manual' ? 'move' : s ? 'pointer' : 'default'
    }
  }
  cursor.value = cur
  if (next !== hoverUid) {
    hoverUid = next
    schedule()
  }
}

function onPointerUp() {
  if (!drag) return
  const d = drag
  drag = null
  guides.x = []
  guides.y = []
  if (d.type === 'pan') cursor.value = 'grab'
  if (d.type === 'create') {
    const r = d.rect
    if (r && r.w >= MIN_SIZE && r.h >= MIN_SIZE) {
      if (slots.value.length >= MAX_SLOTS) say(`Maksimal ${MAX_SLOTS} lubang foto.`)
      else {
        const slot = makeSlot({ ...r, cut: 'rect' })
        slots.value.push(slot)
        selectedUid.value = slot.uid
      }
    }
  }
  frameDirty = true // perbarui hasil pengecekan setelah selesai menyeret
  commit()
  schedule()
}

function createRect(a, b, e) {
  let w = b.x - a.x
  let h = b.y - a.y
  const r = ratio.value ?? (e.shiftKey ? 1 : null)
  if (r) {
    if (Math.abs(w) / r > Math.abs(h)) h = Math.sign(h || 1) * (Math.abs(w) / r)
    else w = Math.sign(w || 1) * Math.abs(h) * r
  }
  let rect = e.altKey
    ? { x: a.x - Math.abs(w), y: a.y - Math.abs(h), w: Math.abs(w) * 2, h: Math.abs(h) * 2 }
    : { x: Math.min(a.x, a.x + w), y: Math.min(a.y, a.y + h), w: Math.abs(w), h: Math.abs(h) }
  // Potong ke dalam gambar.
  const x0 = Math.max(0, rect.x)
  const y0 = Math.max(0, rect.y)
  rect = { x: x0, y: y0, w: Math.min(W.value, rect.x + rect.w) - x0, h: Math.min(H.value, rect.y + rect.h) - y0 }
  return { x: Math.round(rect.x), y: Math.round(rect.y), w: Math.round(rect.w), h: Math.round(rect.h) }
}

function resizeRect(o, handle, dx, dy, e, snapping) {
  const hx = handle.includes('w') ? -1 : handle.includes('e') ? 1 : 0
  const hy = handle.includes('n') ? -1 : handle.includes('s') ? 1 : 0
  const cx = o.x + o.w / 2
  const cy = o.y + o.h / 2
  let x0 = o.x
  let y0 = o.y
  let x1 = o.x + o.w
  let y1 = o.y + o.h
  if (hx < 0) x0 += dx
  if (hx > 0) x1 += dx
  if (hy < 0) y0 += dy
  if (hy > 0) y1 += dy

  if (snapping) {
    const { xs, ys } = snapTargets(o.uid)
    if (hx) {
      const sn = snapValue([hx < 0 ? x0 : x1], xs)
      if (sn) {
        hx < 0 ? (x0 += sn.delta) : (x1 += sn.delta)
        guides.x = [sn.target]
      }
    }
    if (hy) {
      const sn = snapValue([hy < 0 ? y0 : y1], ys)
      if (sn) {
        hy < 0 ? (y0 += sn.delta) : (y1 += sn.delta)
        guides.y = [sn.target]
      }
    }
  }
  // Alt: berubah simetris dari tengah.
  if (e.altKey) {
    if (hx < 0) x1 = 2 * cx - x0
    if (hx > 0) x0 = 2 * cx - x1
    if (hy < 0) y1 = 2 * cy - y0
    if (hy > 0) y0 = 2 * cy - y1
  }

  const r = ratio.value ?? (e.shiftKey ? o.w / o.h : null)
  if (r) {
    let w = x1 - x0
    let h = y1 - y0
    if (hx && hy) {
      if (Math.abs(w) / r > Math.abs(h)) h = Math.sign(h || 1) * (Math.abs(w) / r)
      else w = Math.sign(w || 1) * Math.abs(h) * r
      if (e.altKey) {
        ;[x0, x1, y0, y1] = [cx - w / 2, cx + w / 2, cy - h / 2, cy + h / 2]
      } else {
        hx < 0 ? (x0 = x1 - w) : (x1 = x0 + w)
        hy < 0 ? (y0 = y1 - h) : (y1 = y0 + h)
      }
    } else if (hx) {
      h = Math.abs(w) / r
      ;[y0, y1] = [cy - h / 2, cy + h / 2]
    } else if (hy) {
      w = Math.abs(h) * r
      ;[x0, x1] = [cx - w / 2, cx + w / 2]
    }
  }

  if (x1 < x0) [x0, x1] = [x1, x0]
  if (y1 < y0) [y0, y1] = [y1, y0]
  x0 = Math.max(0, x0)
  y0 = Math.max(0, y0)
  x1 = Math.min(W.value, x1)
  y1 = Math.min(H.value, y1)
  // Terpotong tepi gambar: kecilkan sisi lain supaya rasio tetap.
  if (r) {
    const w = x1 - x0
    const h = y1 - y0
    if (w / h > r + 1e-6) {
      const nw = h * r
      hx < 0 ? (x0 = x1 - nw) : hx > 0 ? (x1 = x0 + nw) : ([x0, x1] = [cx - nw / 2, cx + nw / 2])
    } else if (w / h < r - 1e-6) {
      const nh = w / r
      hy < 0 ? (y0 = y1 - nh) : hy > 0 ? (y1 = y0 + nh) : ([y0, y1] = [cy - nh / 2, cy + nh / 2])
    }
  }
  const x = Math.round(x0)
  const y = Math.round(y0)
  return {
    x,
    y,
    w: Math.max(MIN_SIZE, Math.round(x1) - x),
    h: Math.max(MIN_SIZE, Math.round(y1) - y),
    radius: Math.min(o.radius, Math.floor(Math.min(x1 - x0, y1 - y0) / 2)),
  }
}

function wandAt(p) {
  const result = magicWand(src.value.pixels, p.x, p.y)
  if (result.error) {
    say(result.error)
    return
  }
  const same = slots.value.find((s) => overlapRatio(s, result.slot) > 0.9)
  if (same) {
    selectedUid.value = same.uid
    say(`Area itu sudah menjadi lubang ${numberOf(same)}.`)
    return
  }
  if (slots.value.length >= MAX_SLOTS) {
    say(`Maksimal ${MAX_SLOTS} lubang foto.`)
    return
  }
  slots.value.push(makeSlot(result.slot))
  const slot = slots.value.at(-1) // versi reaktif, supaya numberOf() menemukannya
  selectedUid.value = slot.uid
  say(
    slot.cut === 'dark'
      ? `Lubang ${numberOf(slot)} dibuat dari kotak hitam (${slot.w} × ${slot.h}).`
      : `Lubang ${numberOf(slot)} dibuat dari area warna yang diklik (${slot.w} × ${slot.h}).`,
  )
  commit()
}

function onWheel(e) {
  e.preventDefault()
  const pt = localPoint(e)
  if (e.ctrlKey || e.metaKey) {
    // Ctrl+scroll (juga pinch di touchpad) = zoom di posisi kursor.
    zoomAt(pt.x, pt.y, Math.exp(-e.deltaY * 0.0025))
    return
  }
  const dx = e.shiftKey ? e.deltaY : e.deltaX
  const dy = e.shiftKey ? 0 : e.deltaY
  cam.ox -= dx
  cam.oy -= dy
  schedule()
}

// ---------- Ubah lubang terpilih ----------

function updateSelected(patch, { record = true } = {}) {
  const s = selected.value
  if (!s) return
  Object.assign(s, patch)
  s.w = Math.max(MIN_SIZE, Math.min(W.value, Math.round(s.w)))
  s.h = Math.max(MIN_SIZE, Math.min(H.value, Math.round(s.h)))
  s.x = Math.max(0, Math.min(W.value - s.w, Math.round(s.x)))
  s.y = Math.max(0, Math.min(H.value - s.h, Math.round(s.y)))
  s.radius = Math.max(0, Math.min(Math.floor(Math.min(s.w, s.h) / 2), Math.round(s.radius)))
  if (record) commit()
  schedule()
}

function onNumber(key, event) {
  const v = Number(event.target.value)
  if (!Number.isFinite(v)) return
  updateSelected({ [key]: v })
  event.target.value = selected.value?.[key] ?? ''
}

/** Ubah ukuran lubang terpilih ke rasio, tetap di tengah posisi semula dan muat di dalam gambar. */
function applyRatio(r) {
  const s = selected.value
  if (!s || !r) return
  const cx = s.x + s.w / 2
  const cy = s.y + s.h / 2
  let w = s.w
  let h = w / r
  if (h > H.value) (h = H.value), (w = h * r)
  if (w > W.value) (w = W.value), (h = w / r)
  updateSelected({ x: cx - w / 2, y: cy - h / 2, w, h })
}

function duplicateSelected() {
  const s = selected.value
  if (!s || mode.value !== 'manual') return
  if (slots.value.length >= MAX_SLOTS) {
    say(`Maksimal ${MAX_SLOTS} lubang foto.`)
    return
  }
  const copy = makeSlot({ ...s, x: Math.min(W.value - s.w, s.x + 24), y: Math.min(H.value - s.h, s.y + 24) })
  slots.value.push(copy)
  selectedUid.value = copy.uid
  commit()
}

function removeSlot(slot) {
  if (mode.value === 'auto') slot.enabled = false
  else slots.value = slots.value.filter((s) => s !== slot)
  if (selectedUid.value === slot.uid && mode.value !== 'auto') selectedUid.value = null
  commit()
}

function toggleEnabled(slot) {
  if (!slot.enabled && activeSlots.value.length >= MAX_SLOTS) {
    say(`Maksimal ${MAX_SLOTS} lubang foto. Matikan lubang lain dulu.`)
    return
  }
  slot.enabled = !slot.enabled
  commit()
}

function moveInOrder(slot, dir) {
  const list = [...slots.value]
  const i = list.indexOf(slot)
  const j = i + dir
  if (j < 0 || j >= list.length) return
  ;[list[i], list[j]] = [list[j], list[i]]
  slots.value = list
  commit()
}

function sortSlots() {
  const enabled = sortReadingOrder(slots.value.filter((s) => s.enabled))
  slots.value = [...enabled, ...slots.value.filter((s) => !s.enabled)]
  commit()
  say('Urutan foto diatur: baris demi baris dari kiri atas.')
}

function nudge(dx, dy) {
  const s = selected.value
  if (!s || mode.value !== 'manual') return
  updateSelected({ x: s.x + dx, y: s.y + dy }, { record: false })
  clearTimeout(nudgeTimer)
  nudgeTimer = setTimeout(commit, 400) // banyak tekan panah = satu langkah undo
}
let nudgeTimer = 0

// ---------- Keyboard ----------

function isTyping(e) {
  const t = e.target
  return t instanceof HTMLElement && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName)) && t.type !== 'checkbox'
}

function onKeyDown(e) {
  if (pickerOpen.value) return
  const mod = isMac ? e.metaKey : e.ctrlKey
  if (mod && e.key.toLowerCase() === 's') {
    e.preventDefault()
    save()
    return
  }
  if (isTyping(e)) return
  const key = e.key.toLowerCase()

  if (mod) {
    if (key === 'z') e.shiftKey ? redo() : undo()
    else if (key === 'y') redo()
    else if (key === 'd') duplicateSelected()
    else if (key === '0') fit()
    else if (key === '1') actualSize()
    else if (key === '=' || key === '+') zoomCenter(1.25)
    else if (key === '-') zoomCenter(1 / 1.25)
    else return
    e.preventDefault()
    return
  }

  if (key === ' ') {
    if (!spaceDown.value) {
      spaceDown.value = true
      cursor.value = 'grab'
    }
    e.preventDefault()
    return
  }
  const step = e.shiftKey ? 10 : 1
  const arrows = { arrowleft: [-step, 0], arrowright: [step, 0], arrowup: [0, -step], arrowdown: [0, step] }
  if (arrows[key]) {
    e.preventDefault()
    nudge(...arrows[key])
    return
  }
  if ((key === 'delete' || key === 'backspace') && selected.value) {
    e.preventDefault()
    removeSlot(selected.value)
    return
  }
  if (key === 'escape') {
    if (drag?.type === 'move' || drag?.type === 'resize') Object.assign(drag.slot, drag.orig)
    drag = null
    selectedUid.value = null
    schedule()
    return
  }
  if (key === 'tab' && slots.value.length) {
    e.preventDefault()
    const i = slots.value.findIndex((s) => s.uid === selectedUid.value)
    const n = slots.value.length
    selectedUid.value = slots.value[(i + (e.shiftKey ? n - 1 : 1) + n) % n].uid
    return
  }
  const t = TOOLS.find((x) => x.key.toLowerCase() === key)
  if (t) pickTool(t.id)
}

function onKeyUp(e) {
  if (e.key === ' ') {
    spaceDown.value = false
    if (!drag) cursor.value = 'default'
  }
}

function onBeforeUnload(e) {
  if (dirty.value) e.preventDefault()
}

// ---------- Foto preview ----------

const pickerOpen = ref(false)
const localInput = ref(null)

async function usePhotos(urls, label) {
  try {
    const imgs = await Promise.all(urls.map((u) => loadImage(u)))
    photos.value = imgs.map((img, i) => ({ src: urls[i], img }))
    photoShift.value = 0
    photoSource.value = label
    if (view.value !== 'source') view.value = 'preview'
  } catch {
    say('Sebagian foto gagal dimuat.')
  }
}

async function pickSession(session) {
  pickerOpen.value = false
  try {
    const detail = await getSessionDetail(session.id)
    const ids = detail.photos.length ? detail.photos : [detail.main]
    await usePhotos(ids.map((id) => `/f/${id}`), session.code ? `Sesi ${session.code.slice(0, 3)} ${session.code.slice(3)}` : 'Sesi')
  } catch {
    say('Foto sesi gagal dimuat.')
  }
}

function onLocalPhotos(e) {
  const files = [...e.target.files].filter((f) => f.type.startsWith('image/'))
  e.target.value = ''
  if (!files.length) return
  for (const p of photos.value) if (p.src.startsWith('blob:')) URL.revokeObjectURL(p.src)
  usePhotos(files.map((f) => URL.createObjectURL(f)), `${files.length} foto dari komputer`)
}

function clearPhotos() {
  for (const p of photos.value) if (p.src.startsWith('blob:')) URL.revokeObjectURL(p.src)
  photos.value = []
  photoSource.value = ''
}

/** Pertama kali dibuka: isi preview dengan foto dari sesi terbaru (jika ada). */
async function loadLatestSession() {
  try {
    const [latest] = await listSessions(1)
    if (latest && !photos.value.length) await pickSession(latest)
  } catch {
    // Tidak masalah: preview tetap menampilkan kotak kosong.
  }
}

// ---------- Ganti PNG & simpan ----------

const replaceInput = ref(null)

async function onReplace(e) {
  const file = e.target.files[0]
  e.target.value = ''
  if (!file) return
  try {
    const next = await loadSourceFile(file)
    if (next.canvas.width !== W.value || next.canvas.height !== H.value) {
      say(`Ukuran PNG baru ${next.canvas.width}×${next.canvas.height}, harus sama: ${W.value}×${H.value}.`)
      return
    }
    src.value = next
    pendingSource = next.blob
    detection.value = detectHoles(next.pixels)
    historyTick.value++
    say('PNG diganti. Lubang foto tetap di posisi yang sama.')
  } catch (err) {
    say(err.message)
  }
}

const saving = ref(false)
const saveError = ref('')
const savedAt = ref(null)
const canSave = computed(() => !saving.value && name.value.trim() && !checks.value.problems.length)

async function save() {
  if (saving.value) return
  if (frameDirty) rebuildFrame()
  checks.value = checkTemplate(frameCanvas.value, activeSlots.value)
  if (!name.value.trim()) {
    saveError.value = 'Isi nama bingkai dulu.'
    return
  }
  if (checks.value.problems.length) {
    saveError.value = checks.value.problems[0]
    return
  }
  saving.value = true
  saveError.value = ''
  try {
    const frame = await canvasToPng(frameCanvas.value)
    const meta = {
      name: name.value.trim(),
      active: active.value,
      mode: mode.value,
      slots: activeSlots.value.map(({ x, y, w, h, cut, radius }) => ({ x, y, w, h, cut, radius: cut === 'rect' ? radius : 0 })),
    }
    const saved = await saveCustomTemplate(templateId.value, meta, frame, pendingSource)
    templateId.value = saved.id
    pendingSource = null
    savedState.value = stateKey()
    savedAt.value = new Date()
    emit('saved', saved)
  } catch (e) {
    saveError.value = e.unauthorized ? 'Sesi login habis. Muat ulang halaman lalu login.' : e.message || 'Gagal menyimpan.'
  } finally {
    saving.value = false
  }
}

function close() {
  if (dirty.value && !confirm('Perubahan belum disimpan. Tetap keluar?')) return
  emit('close')
}

// ---------- Siklus hidup ----------

watch([view, showOutlines, selectedUid, slots], schedule, { deep: true })

onMounted(() => {
  resizeObserver = new ResizeObserver(([entry]) => {
    const box = entry.contentRect
    dpr = window.devicePixelRatio || 1
    cssW = box.width
    cssH = box.height
    canvasEl.value.width = Math.round(cssW * dpr)
    canvasEl.value.height = Math.round(cssH * dpr)
    if (!fitted && cssW > 0) {
      fitted = true
      fit()
    }
    schedule()
  })
  resizeObserver.observe(stageEl.value)
  canvasEl.value.addEventListener('wheel', onWheel, { passive: false })
  window.addEventListener('keydown', onKeyDown)
  window.addEventListener('keyup', onKeyUp)
  window.addEventListener('beforeunload', onBeforeUnload)
  loadLatestSession()
})

onBeforeUnmount(() => {
  resizeObserver?.disconnect()
  cancelAnimationFrame(raf)
  clearTimeout(toastTimer)
  clearTimeout(nudgeTimer)
  window.removeEventListener('keydown', onKeyDown)
  window.removeEventListener('keyup', onKeyUp)
  window.removeEventListener('beforeunload', onBeforeUnload)
  clearPhotos()
})

const modKey = isMac ? '⌘' : 'Ctrl'
const ratioText = (s) => {
  const r = s.w / s.h
  return `${r.toFixed(2)} : 1${Math.abs(r - CAMERA_RATIO) < 0.02 ? ' · pas kamera' : ''}`
}
</script>

<template>
  <div class="editor">
    <!-- Bar atas: nama, mode, simpan -->
    <header class="bar">
      <button class="tbtn" title="Kembali ke daftar bingkai" @click="close">← Daftar</button>
      <input v-model="name" class="name" maxlength="60" placeholder="Nama bingkai" @change="historyTick++" />
      <div class="seg" role="radiogroup" aria-label="Cara menentukan lubang foto">
        <button :class="{ on: mode === 'auto' }" role="radio" :aria-checked="mode === 'auto'" @click="setMode('auto')"
          title="Sistem mencari kotak hitam pekat dari Canva">Otomatis</button>
        <button :class="{ on: mode === 'manual' }" role="radio" :aria-checked="mode === 'manual'" @click="setMode('manual')"
          title="Atur dan gambar lubang sendiri">Atur sendiri</button>
      </div>
      <div class="spacer"></div>
      <button class="tbtn icon" :disabled="!canUndo" :title="`Urungkan (${modKey}+Z)`" @click="undo">↶</button>
      <button class="tbtn icon" :disabled="!canRedo" :title="`Ulangi (${modKey}+Shift+Z)`" @click="redo">↷</button>
      <label class="check" title="Tampilkan bingkai ini di photobox dan editor tamu">
        <input v-model="active" type="checkbox" @change="historyTick++" /> Tampil di photobox
      </label>
      <span v-if="savedAt && !dirty" class="saved">Tersimpan ✓</span>
      <button class="tbtn primary" :disabled="!canSave" :title="`Simpan (${modKey}+S)`" @click="save">
        <span v-if="saving" class="spinner"></span>{{ templateId ? 'Simpan' : 'Simpan bingkai' }}
      </button>
    </header>

    <!-- Bar opsi alat (seperti options bar Photoshop) -->
    <div class="options">
      <strong>{{ currentTool.label }}</strong>
      <span class="hint">{{ mode === 'auto' && !['hand', 'zoom'].includes(tool) ? 'Mode otomatis: klik lubang untuk melihat detailnya. Pilih "Atur sendiri" untuk mengubah posisi atau menggambar lubang.' : currentTool.hint }}</span>
      <div class="spacer"></div>
      <label v-if="mode === 'manual'" class="opt">
        Rasio
        <select v-model="ratioId">
          <option v-for="r in RATIOS" :key="r.id" :value="r.id">{{ r.label }}</option>
        </select>
      </label>
      <label v-if="mode === 'manual'" class="check" title="Menempel ke tepi gambar, tengah, dan lubang lain. Tahan Ctrl untuk mematikan sementara.">
        <input v-model="snapOn" type="checkbox" /> Snap
      </label>
      <label class="check"><input v-model="showOutlines" type="checkbox" /> Garis lubang</label>
    </div>

    <div class="work">
      <!-- Kotak alat -->
      <nav class="tools" aria-label="Alat">
        <button
          v-for="t in TOOLS"
          :key="t.id"
          class="tool"
          :class="{ on: tool === t.id, off: toolDisabled(t) }"
          :title="`${t.label} (${t.key})`"
          :aria-pressed="tool === t.id"
          @click="pickTool(t.id)"
        >
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
            <path v-if="t.id === 'move'" d="M5 3l14 8-6.2 1.6L9.6 19z" />
            <rect v-else-if="t.id === 'rect'" x="4" y="5" width="16" height="14" rx="1" stroke-dasharray="3 2.4" />
            <g v-else-if="t.id === 'wand'"><path d="M4 20l11-11" /><path d="M15 3v3M18.5 5.5l-2 2M21 9h-3M13 6l-1.5-1.5M18 12l1.5 1.5" /></g>
            <path v-else-if="t.id === 'hand'" d="M8 13V5.5a1.5 1.5 0 013 0V11m0-6.5a1.5 1.5 0 013 0V11m0-5a1.5 1.5 0 013 0v7.5c0 3.6-2.4 6.5-6 6.5-2.4 0-3.9-.9-5.3-2.8L4 13.8a1.5 1.5 0 012.3-1.9L8 13.5" />
            <g v-else><circle cx="10.5" cy="10.5" r="6" /><path d="M15 15l5 5M8 10.5h5M10.5 8v5" /></g>
          </svg>
          <kbd>{{ t.key }}</kbd>
        </button>
      </nav>

      <!-- Kanvas -->
      <div ref="stageEl" class="stage">
        <canvas
          ref="canvasEl"
          :style="{ cursor }"
          @pointerdown="onPointerDown"
          @pointermove="onPointerMove"
          @pointerup="onPointerUp"
          @pointercancel="onPointerUp"
          @pointerleave="pointerInfo = null"
          @contextmenu.prevent
        ></canvas>
        <p v-if="mode === 'auto' && !slots.length" class="empty">
          Tidak ada kotak hitam pekat yang ditemukan.<br />
          Pilih <b>Atur sendiri</b> untuk menggambar lubang foto.
        </p>
        <transition name="fade"><p v-if="toast" class="toast">{{ toast }}</p></transition>
        <div class="status">
          <div class="seg small">
            <button :class="{ on: view === 'preview' }" title="Bingkai jadi + foto contoh" @click="view = 'preview'">Preview foto</button>
            <button :class="{ on: view === 'frame' }" title="Bingkai jadi; kotak-kotak = transparan" @click="view = 'frame'">Bingkai</button>
            <button :class="{ on: view === 'source' }" title="PNG asli dari Canva" @click="view = 'source'">Asli</button>
          </div>
          <div class="spacer"></div>
          <span v-if="pointerInfo" class="coord">X {{ pointerInfo.x }} · Y {{ pointerInfo.y }}</span>
          <span class="coord">{{ W }} × {{ H }} px</span>
          <button class="tbtn icon" :title="`Perkecil (${modKey}+−)`" @click="zoomCenter(1 / 1.25)">−</button>
          <button class="tbtn zoom" :title="`Ukuran asli 100% (${modKey}+1)`" @click="actualSize">{{ zoomPercent }}%</button>
          <button class="tbtn icon" :title="`Perbesar (${modKey}++)`" @click="zoomCenter(1.25)">+</button>
          <button class="tbtn" :title="`Muat di layar (${modKey}+0)`" @click="fit">Pas layar</button>
        </div>
      </div>

      <!-- Panel kanan -->
      <aside class="panel">
        <section>
          <div class="head">
            <h3>Lubang foto <span class="count" :class="{ bad: activeSlots.length > MAX_SLOTS }">{{ activeSlots.length }}/{{ MAX_SLOTS }}</span></h3>
            <button v-if="activeSlots.length > 1" class="link" title="Urutkan baris demi baris dari kiri atas" @click="sortSlots">Urutkan</button>
          </div>
          <p v-if="!slots.length" class="muted small">
            {{ mode === 'manual' ? 'Gambar lubang dengan alat Kotak (M) atau klik kotak hitam dengan Tongkat ajaib (W).' : 'Belum ada lubang.' }}
          </p>
          <ul class="layers">
            <li
              v-for="(s, i) in slots"
              :key="s.uid"
              :class="{ sel: s.uid === selectedUid, off: !s.enabled }"
              @click="selectedUid = s.uid"
            >
              <input v-if="mode === 'auto'" type="checkbox" :checked="s.enabled" title="Pakai lubang ini" @click.stop @change="toggleEnabled(s)" />
              <span class="sw" :style="{ background: colorOf(s) }">{{ s.enabled ? numberOf(s) : '–' }}</span>
              <span class="lname">{{ s.enabled ? `Foto ${numberOf(s)}` : 'Tidak dipakai' }}</span>
              <span class="dim">{{ s.w }}×{{ s.h }}</span>
              <button class="mini" title="Naikkan urutan" :disabled="i === 0" @click.stop="moveInOrder(s, -1)">▲</button>
              <button class="mini" title="Turunkan urutan" :disabled="i === slots.length - 1" @click.stop="moveInOrder(s, 1)">▼</button>
              <button v-if="mode === 'manual'" class="mini" title="Hapus (Delete)" @click.stop="removeSlot(s)">✕</button>
            </li>
          </ul>
        </section>

        <section v-if="selected">
          <h3>Foto {{ selected.enabled ? numberOf(selected) : '(tidak dipakai)' }}</h3>
          <div class="grid4">
            <label v-for="k in ['x', 'y', 'w', 'h']" :key="k">
              <span>{{ { x: 'X', y: 'Y', w: 'Lebar', h: 'Tinggi' }[k] }}</span>
              <input type="number" :value="selected[k]" :disabled="mode !== 'manual'" @change="onNumber(k, $event)" />
            </label>
          </div>
          <p class="muted small">Rasio {{ ratioText(selected) }}</p>
          <template v-if="mode === 'manual'">
            <label class="field">
              <span>Jenis lubang</span>
              <select :value="selected.cut" @change="updateSelected({ cut: $event.target.value })">
                <option value="dark">Hanya area hitam (kotak hitam Canva)</option>
                <option value="rect">Kotak penuh</option>
              </select>
            </label>
            <label v-if="selected.cut === 'rect'" class="field">
              <span>Sudut membulat: {{ selected.radius }} px</span>
              <input
                type="range"
                min="0"
                :max="Math.floor(Math.min(selected.w, selected.h) / 2)"
                :value="selected.radius"
                @input="updateSelected({ radius: +$event.target.value }, { record: false })"
                @change="commit"
              />
            </label>
            <div class="row">
              <button class="tbtn" title="Ubah ke rasio foto kamera agar foto tidak terpotong" @click="applyRatio(CAMERA_RATIO)">Rasio kamera 16:9</button>
              <button class="tbtn" :title="`Duplikat (${modKey}+D)`" @click="duplicateSelected">Duplikat</button>
              <button class="tbtn danger" title="Hapus (Delete)" @click="removeSlot(selected)">Hapus</button>
            </div>
          </template>
        </section>

        <section>
          <div class="head">
            <h3>Foto preview</h3>
            <button v-if="photos.length" class="link" @click="clearPhotos">Kosongkan</button>
          </div>
          <p class="muted small">{{ photoSource || 'Pilih foto yang sudah ada untuk melihat hasil bingkai.' }}</p>
          <div v-if="photos.length" class="thumbs">
            <img v-for="(p, i) in photos" :key="p.src + i" :src="p.src" alt="" />
          </div>
          <div class="row">
            <button class="tbtn" @click="pickerOpen = true">Pilih dari sesi</button>
            <button class="tbtn" @click="localInput.click()">Dari komputer</button>
            <button v-if="photos.length > 1" class="tbtn" title="Geser foto ke lubang berikutnya" @click="photoShift = (photoShift + 1) % photos.length">Tukar urutan</button>
          </div>
          <input ref="localInput" type="file" accept="image/*" multiple hidden @change="onLocalPhotos" />
        </section>

        <section v-if="checks.problems.length || checks.notes.length || saveError">
          <h3>Pengecekan</h3>
          <ul class="checks">
            <li v-if="saveError" class="bad">{{ saveError }}</li>
            <li v-for="p in checks.problems" :key="p" class="bad">{{ p }}</li>
            <li v-for="n in checks.notes" :key="n" class="warn">{{ n }}</li>
          </ul>
        </section>
        <section v-else-if="activeSlots.length">
          <p class="ok small">✓ Siap disimpan. Foto diisi ke lubang 1–{{ activeSlots.length }} sesuai urutan di atas.</p>
        </section>

        <section>
          <h3>File PNG</h3>
          <p class="muted small">{{ src.fileName }}</p>
          <button class="tbtn" title="Ganti dengan PNG baru berukuran sama (mis. setelah desain diperbaiki di Canva)" @click="replaceInput.click()">Ganti PNG…</button>
          <input ref="replaceInput" type="file" accept="image/png,image/jpeg" hidden @change="onReplace" />
        </section>

        <details class="keys">
          <summary>Pintasan keyboard</summary>
          <dl>
            <dt>V M W H Z</dt><dd>Ganti alat</dd>
            <dt>Spasi + seret</dt><dd>Geser tampilan</dd>
            <dt>{{ modKey }} + scroll</dt><dd>Zoom</dd>
            <dt>Panah / Shift+Panah</dt><dd>Geser lubang 1 / 10 px</dd>
            <dt>Shift saat menyeret</dt><dd>Kunci arah / rasio</dd>
            <dt>Alt saat menyeret</dt><dd>Duplikat / dari tengah</dd>
            <dt>Ctrl saat menyeret</dt><dd>Matikan snap</dd>
            <dt>Tab</dt><dd>Pilih lubang berikutnya</dd>
            <dt>{{ modKey }}+D</dt><dd>Duplikat</dd>
            <dt>Delete</dt><dd>Hapus lubang</dd>
            <dt>{{ modKey }}+Z / Shift+Z</dt><dd>Urungkan / ulangi</dd>
            <dt>{{ modKey }}+0 / 1</dt><dd>Pas layar / 100%</dd>
            <dt>{{ modKey }}+S</dt><dd>Simpan</dd>
          </dl>
        </details>
      </aside>
    </div>

    <SessionPicker v-if="pickerOpen" @pick="pickSession" @close="pickerOpen = false" />
  </div>
</template>

<style scoped>
.editor {
  display: grid;
  grid-template-rows: auto auto minmax(0, 1fr);
  height: 100%;
  font-size: 14px;
}

.bar,
.options {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 8px 12px;
  border-bottom: 1px solid var(--line);
  background: var(--surface);
  min-width: 0;
}

.options {
  background: var(--bg);
  min-height: 42px;
  padding: 6px 14px;
}

.options .hint {
  color: var(--text-muted);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  min-width: 0;
}

.spacer {
  flex: 1;
}

.name {
  width: min(280px, 28vw);
  padding: 8px 10px;
  border-radius: 8px;
  border: 1px solid var(--line-strong);
  background: var(--bg);
  color: var(--text);
  font: inherit;
  font-weight: 600;
}

.name:focus {
  outline: none;
  border-color: var(--gold);
}

.tbtn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 6px;
  min-height: 34px;
  padding: 0 12px;
  border-radius: 8px;
  border: 1px solid var(--line-strong);
  background: rgba(244, 241, 234, 0.05);
  color: var(--text);
  font-size: 13px;
  font-weight: 600;
  white-space: nowrap;
}

.tbtn:hover:not(:disabled) {
  background: rgba(244, 241, 234, 0.1);
}

.tbtn:disabled {
  opacity: 0.35;
  cursor: default;
}

.tbtn.icon {
  width: 34px;
  padding: 0;
  font-size: 17px;
}

.tbtn.zoom {
  min-width: 58px;
  font-variant-numeric: tabular-nums;
}

.tbtn.primary {
  background: var(--gold);
  border-color: var(--gold);
  color: #1a1408;
  padding: 0 18px;
}

.tbtn.primary:hover:not(:disabled) {
  background: #d6b46e;
}

.tbtn.danger {
  color: #f0b4ae;
  border-color: rgba(163, 58, 55, 0.6);
}

.seg {
  display: inline-flex;
  padding: 3px;
  border-radius: 10px;
  background: var(--bg);
  border: 1px solid var(--line-strong);
}

.seg button {
  padding: 6px 14px;
  border: none;
  border-radius: 7px;
  background: transparent;
  color: var(--text-muted);
  font-size: 13px;
  font-weight: 600;
}

.seg button.on {
  background: var(--gold);
  color: #1a1408;
}

.seg.small button {
  padding: 4px 10px;
  font-size: 12px;
}

.check,
.opt {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  color: var(--text-muted);
  white-space: nowrap;
  cursor: pointer;
}

.check input {
  accent-color: var(--gold);
}

select,
input[type='number'] {
  padding: 5px 8px;
  border-radius: 7px;
  border: 1px solid var(--line-strong);
  background: var(--bg);
  color: var(--text);
  font: inherit;
  font-size: 13px;
}

.saved {
  color: #7fd19a;
  font-weight: 600;
}

.work {
  display: grid;
  grid-template-columns: 52px minmax(0, 1fr) 320px;
  min-height: 0;
}

.tools {
  display: flex;
  flex-direction: column;
  gap: 4px;
  padding: 8px 6px;
  border-right: 1px solid var(--line);
  background: var(--surface);
}

.tool {
  position: relative;
  display: grid;
  place-items: center;
  width: 40px;
  height: 40px;
  border-radius: 8px;
  border: 1px solid transparent;
  background: transparent;
  color: var(--text-muted);
}

.tool svg {
  width: 21px;
  height: 21px;
}

.tool:hover {
  background: rgba(244, 241, 234, 0.07);
  color: var(--text);
}

.tool.on {
  background: var(--gold-soft);
  border-color: rgba(201, 164, 92, 0.55);
  color: var(--gold);
}

.tool.off {
  opacity: 0.3;
}

.tool kbd {
  position: absolute;
  right: 2px;
  bottom: 1px;
  font: 600 9px var(--sans);
  opacity: 0.6;
}

.stage {
  position: relative;
  min-width: 0;
  min-height: 0;
  overflow: hidden;
}

.stage canvas {
  position: absolute;
  inset: 0;
  width: 100%;
  height: 100%;
  touch-action: none;
}

.empty {
  position: absolute;
  top: 50%;
  left: 50%;
  transform: translate(-50%, -50%);
  margin: 0;
  padding: 18px 24px;
  border-radius: 12px;
  background: rgba(7, 12, 10, 0.9);
  text-align: center;
  line-height: 1.6;
  pointer-events: none;
}

.toast {
  position: absolute;
  left: 50%;
  bottom: 60px;
  transform: translateX(-50%);
  margin: 0;
  padding: 10px 16px;
  border-radius: 10px;
  background: rgba(7, 12, 10, 0.92);
  border: 1px solid var(--line-strong);
  max-width: 80%;
  text-align: center;
  pointer-events: none;
}

.fade-enter-active,
.fade-leave-active {
  transition: opacity 0.2s;
}

.fade-enter-from,
.fade-leave-to {
  opacity: 0;
}

.status {
  position: absolute;
  left: 0;
  right: 0;
  bottom: 0;
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 8px 12px;
  background: linear-gradient(transparent, rgba(7, 12, 10, 0.85) 40%);
}

.coord {
  color: var(--text-muted);
  font-size: 12px;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}

.panel {
  overflow-y: auto;
  border-left: 1px solid var(--line);
  background: var(--surface);
  user-select: text;
}

.panel section {
  padding: 14px 16px;
  border-bottom: 1px solid var(--line);
}

.panel h3 {
  margin: 0 0 10px;
  font-size: 13px;
  font-weight: 700;
  letter-spacing: 0.04em;
}

.head {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
}

.count {
  margin-left: 6px;
  color: var(--text-muted);
  font-weight: 600;
}

.count.bad {
  color: #ff8a80;
}

.link {
  border: none;
  background: none;
  color: var(--gold);
  font-size: 12px;
  font-weight: 600;
  padding: 0;
}

.small {
  font-size: 12px;
  line-height: 1.5;
  margin: 0 0 10px;
}

.layers {
  list-style: none;
  margin: 0;
  padding: 0;
  display: grid;
  gap: 3px;
}

.layers li {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 5px 6px;
  border-radius: 8px;
  cursor: pointer;
}

.layers li:hover {
  background: rgba(244, 241, 234, 0.05);
}

.layers li.sel {
  background: var(--gold-soft);
}

.layers li.off .lname,
.layers li.off .dim {
  opacity: 0.5;
}

.layers input {
  accent-color: var(--gold);
}

.sw {
  display: grid;
  place-items: center;
  width: 22px;
  height: 22px;
  border-radius: 6px;
  color: #fff;
  font-size: 11px;
  font-weight: 700;
  flex: none;
}

.lname {
  flex: 1;
  font-weight: 600;
}

.dim {
  color: var(--text-muted);
  font-size: 12px;
  font-variant-numeric: tabular-nums;
}

.mini {
  width: 22px;
  height: 22px;
  padding: 0;
  border: none;
  border-radius: 5px;
  background: transparent;
  color: var(--text-muted);
  font-size: 10px;
}

.mini:hover:not(:disabled) {
  background: rgba(244, 241, 234, 0.1);
  color: var(--text);
}

.mini:disabled {
  opacity: 0.25;
}

.grid4 {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 6px;
  margin-bottom: 6px;
}

.grid4 label,
.field {
  display: grid;
  gap: 4px;
  color: var(--text-muted);
  font-size: 11px;
  font-weight: 600;
}

.field {
  margin: 8px 0;
}

.field input[type='range'] {
  accent-color: var(--gold);
}

.grid4 input {
  width: 100%;
  min-width: 0;
}

.row {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  margin-top: 8px;
}

.thumbs {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 4px;
}

.thumbs img {
  width: 100%;
  aspect-ratio: 16 / 9;
  object-fit: cover;
  border-radius: 4px;
  background: #000;
}

.checks {
  margin: 0;
  padding-left: 18px;
  font-size: 12px;
  line-height: 1.5;
}

.bad {
  color: #ff8a80;
}

.warn {
  color: #ffd479;
}

.ok {
  color: #7fd19a;
}

.keys {
  padding: 12px 16px 20px;
  color: var(--text-muted);
  font-size: 12px;
}

.keys summary {
  cursor: pointer;
  font-weight: 600;
}

.keys dl {
  display: grid;
  grid-template-columns: auto 1fr;
  gap: 4px 12px;
  margin: 10px 0 0;
}

.keys dt {
  color: var(--text);
  font-weight: 600;
}

.keys dd {
  margin: 0;
}

@media (max-width: 1100px) {
  .work {
    grid-template-columns: 52px minmax(0, 1fr) 270px;
  }

  .options .hint {
    display: none;
  }
}
</style>
