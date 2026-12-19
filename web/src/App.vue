<script setup>
import {
  ref,
  shallowRef,
  computed,
  watch,
  onMounted,
  onBeforeUnmount,
} from "vue";
import { useCamera } from "./composables/useCamera.js";
import { loadTemplates, usableTemplates } from "./lib/templates.js";
import { compose, canvasToJpeg, downscale, toDataUrl } from "./lib/compose.js";
import {
  getConfig,
  uploadPhoto,
  createSession,
  uploadErrorMessage,
  goToLogin,
  formatCode,
} from "./lib/api.js";
import { makeQr } from "./lib/qr.js";
import { fatalError } from "./lib/fatal.js";
import { EVENT } from "./lib/event.js";
import EditorScreen from "./components/EditorScreen.vue";
import TimerBadge from "./components/TimerBadge.vue";
import OperatorPanel from "./components/OperatorPanel.vue";

const MAX_SHOTS = 8; // tamu memilih jumlah foto di awal sesi, maksimal 8
const COUNT_SECONDS = 30; // layar pilih jumlah foto; tidak disentuh = kembali ke beranda
const TUTORIAL_SECONDS = 15;
const SHOT_COUNTDOWN_SECONDS = 5;
const BETWEEN_SHOTS_MS = 1200;
const AFTER_LAST_SHOT_MS = 800;
const MAX_RETAKES = 3;
const REVIEW_SECONDS = 20;
const EDIT_SECONDS = 40;
const RESULT_TIMEOUT_S = 60;
const PREVIEW_WIDTH = 1280;

const {
  videoEl,
  stream,
  devices,
  deviceId,
  error: cameraError,
  starting: cameraStarting,
  start: startCamera,
  select: selectCamera,
  grab,
} = useCamera();

// home -> count -> tutorial -> capture -> review -> [capture ulang] -> edit -> processing -> result
const phase = ref("home");
const templates = ref([]);
const templatesState = ref("loading"); // loading | ready | error
const selectedTemplateId = ref("");
const serverDown = ref(false);
const notice = ref("");
const panelOpen = ref(false);

const videoAspect = ref(16 / 9);
const tutorialLeft = ref(0);
const shotCount = ref(MAX_SHOTS);
const shotIndex = ref(0);
const thumbs = ref([]);
const countdown = ref(0);
const nextPose = ref(false);
const nextPoseText = ref("");
const captureMode = ref("main"); // main | retake
const captureQueue = ref([]); // indeks foto yang sedang diambil
const queuePos = ref(0);
const retakePicks = ref([]);
const retakeUsed = ref(false);
const flash = ref(false);
const editorRef = ref(null);

const processStep = ref("compose"); // compose | upload
const uploadProgress = ref(0);
const processError = ref("");
const resultBlob = shallowRef(null);
const resultUrl = ref("");
const sessionResult = ref(null);

const qrDataUrl = ref("");
const secondsLeft = ref(0); // sisa waktu fase yang punya timer (review, edit, result)

let session = 0;
let shots = []; // canvas resolusi penuh
const previewShots = shallowRef([]); // salinan kecil untuk editor
let edit = null; // hasil editor: { template, assignment, transforms, filter }
let uploaded = { main: null, raw: [] };
let ticker = 0;

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

const showCamera = computed(() =>
  ["home", "tutorial", "capture"].includes(phase.value),
);
const viewportStyle = computed(() => ({ "--ar": videoAspect.value }));
const canStart = computed(
  () =>
    !!stream.value &&
    templatesState.value === "ready" &&
    templates.value.length > 0,
);
const uploadTotal = computed(() => previewShots.value.length + 1);
const maxRetakes = computed(() => Math.min(MAX_RETAKES, shotCount.value));

// Beranda: satu kartu per desain (varian 2 foto dipilih otomatis sesuai jumlah foto).
const homeTemplates = computed(() => {
  const seen = new Set();
  return templates.value.filter((t) => {
    const g = t.group || t.id;
    if (seen.has(g)) return false;
    seen.add(g);
    return true;
  });
});

// Pilihan jumlah foto: hanya jumlah yang punya minimal satu bingkai yang muat.
const countOptions = computed(() =>
  Array.from({ length: MAX_SHOTS }, (_, i) => {
    const n = i + 1;
    return { n, frames: usableTemplates(templates.value, n).length };
  }).filter((o) => o.frames > 0),
);
const minShots = computed(() => countOptions.value[0]?.n ?? MAX_SHOTS);
const captureLabel = computed(() =>
  captureMode.value === "retake"
    ? {
        main: `Foto ulang ${queuePos.value + 1}`,
        sub: `dari ${captureQueue.value.length}`,
      }
    : { main: `Foto ${shotIndex.value + 1}`, sub: `dari ${shotCount.value}` },
);

function onVideoMeta() {
  const v = videoEl.value;
  if (v?.videoWidth && v.videoHeight)
    videoAspect.value = v.videoWidth / v.videoHeight;
}

// ---------- Timer per fase ----------

function clearPhaseTimers() {
  clearInterval(ticker);
}

function startPhaseTimer(seconds, onDone) {
  secondsLeft.value = seconds;
  ticker = setInterval(() => {
    if (--secondsLeft.value > 0) return;
    clearInterval(ticker);
    onDone();
  }, 1000);
}

watch(phase, (p) => {
  clearPhaseTimers();
  if (p === "home") checkServer();
  else if (p === "count") startPhaseTimer(COUNT_SECONDS, goHome);
  else if (p === "review") startPhaseTimer(REVIEW_SECONDS, continueToEdit);
  // Waktu edit habis: hasil disimpan apa adanya supaya antrean tamu tetap jalan.
  else if (p === "edit")
    startPhaseTimer(EDIT_SECONDS, () => editorRef.value?.finish());
  else if (p === "result") startPhaseTimer(RESULT_TIMEOUT_S, goHome);
});

// ---------- Data awal ----------

async function fetchTemplates() {
  templatesState.value = "loading";
  try {
    templates.value = await loadTemplates();
    templatesState.value = templates.value.length ? "ready" : "error";
    if (!templates.value.some((t) => t.id === selectedTemplateId.value))
      selectedTemplateId.value = templates.value[0]?.id ?? "";
  } catch (e) {
    console.error(e);
    templatesState.value = "error";
  }
}

async function checkServer() {
  try {
    await getConfig();
    serverDown.value = false;
  } catch (e) {
    // Login perangkat kedaluwarsa (mis. AdminSecret diganti): kembali ke halaman kunci.
    // Hanya dicek di beranda/awal, jadi tidak pernah memutus sesi foto tamu yang sedang berjalan.
    if (e?.unauthorized && phase.value === "home") {
      goToLogin();
      return;
    }
    serverDown.value = true;
  }
}

// ---------- Alur ----------

function setResult(blob) {
  if (resultUrl.value) URL.revokeObjectURL(resultUrl.value);
  resultBlob.value = blob;
  resultUrl.value = blob ? URL.createObjectURL(blob) : "";
}

function resetSession() {
  session++;
  shots = [];
  previewShots.value = [];
  thumbs.value = [];
  edit = null;
  uploaded = { main: null, raw: [] };
  setResult(null);
  sessionResult.value = null;
  qrDataUrl.value = "";
  processError.value = "";
  countdown.value = 0;
  nextPose.value = false;
  tutorialLeft.value = 0;
  retakePicks.value = [];
  retakeUsed.value = false;
}

function goHome() {
  resetSession();
  phase.value = "home";
  refreshTemplates();
}

/**
 * Muat ulang daftar template diam-diam (tanpa layar memuat), supaya bingkai baru dari halaman designer
 * langsung muncul di beranda. Jika gagal, daftar lama tetap dipakai.
 */
async function refreshTemplates() {
  if (templatesState.value !== "ready") return;
  try {
    const list = await loadTemplates();
    if (!list.length || phase.value !== "home") return;
    templates.value = list;
    if (!list.some((t) => t.id === selectedTemplateId.value)) selectedTemplateId.value = list[0].id;
  } catch (e) {
    console.error(e);
  }
}

/** Layar penuh di tablet (harus dipanggil dari sentuhan tamu). Di Chrome kiosk tidak berpengaruh. */
function enterFullscreen() {
  const el = document.documentElement;
  if (document.fullscreenElement || document.webkitFullscreenElement) return;
  const request = el.requestFullscreen ?? el.webkitRequestFullscreen;
  try {
    request?.call(el)?.catch?.(() => {});
  } catch {
    // Browser menolak layar penuh; aplikasi tetap berjalan biasa.
  }
}

/** Tombol Mulai di beranda: tamu memilih dulu berapa kali foto. */
function openCount() {
  if (!canStart.value) return;
  enterFullscreen();
  keepAwake();
  notice.value = "";
  phase.value = "count";
}

function chooseCount(n) {
  if (phase.value !== "count" || !countOptions.value.some((o) => o.n === n)) return;
  shotCount.value = n;
  startSession();
}

async function startSession() {
  if (!canStart.value) return;
  resetSession();
  const my = session;
  phase.value = "tutorial";
  for (
    tutorialLeft.value = TUTORIAL_SECONDS;
    tutorialLeft.value > 0;
    tutorialLeft.value--
  ) {
    await sleep(1000);
    if (my !== session || phase.value !== "tutorial") return;
  }
  runCapture(my);
}

function skipTutorial() {
  if (phase.value === "tutorial") runCapture(session);
}

/**
 * Ambil foto untuk indeks-indeks tertentu. Sesi awal: semua foto (sesuai jumlah pilihan tamu). Retake: hanya foto yang dipilih,
 * dan foto baru menggantikan foto lama di posisi yang sama.
 */
async function runCapture(
  my,
  indices = [...Array(shotCount.value).keys()],
  retake = false,
) {
  captureMode.value = retake ? "retake" : "main";
  captureQueue.value = indices;
  if (retake) for (const i of indices) thumbs.value[i] = null;
  else thumbs.value = Array(shotCount.value).fill(null);
  phase.value = "capture";

  for (let k = 0; k < indices.length; k++) {
    const i = indices[k];
    shotIndex.value = i;
    queuePos.value = k;
    if (k > 0 || retake) {
      nextPoseText.value = k === 0 ? "Siap foto ulang" : "Ganti gaya";
      nextPose.value = true;
      await sleep(BETWEEN_SHOTS_MS);
      nextPose.value = false;
    }
    for (let n = SHOT_COUNTDOWN_SECONDS; n > 0; n--) {
      if (my !== session) return;
      countdown.value = n;
      await sleep(1000);
    }
    if (my !== session) return;
    countdown.value = 0;

    const frame = grab();
    if (!frame) {
      goHome();
      notice.value = "Kamera terputus saat memotret. Silakan coba lagi.";
      return;
    }
    shots[i] = frame;
    const preview = downscale(frame, PREVIEW_WIDTH);
    const previews = [...previewShots.value];
    previews[i] = preview;
    previewShots.value = previews;
    thumbs.value[i] = toDataUrl(preview);
    flash.value = true;
    setTimeout(() => (flash.value = false), 150);
  }

  await sleep(AFTER_LAST_SHOT_MS);
  if (my !== session) return;
  phase.value = retake ? "edit" : "review";
}

// ---------- Retake (sekali, maksimal 3 foto) ----------

function toggleRetake(i) {
  const picks = retakePicks.value;
  if (picks.includes(i)) retakePicks.value = picks.filter((p) => p !== i);
  else if (picks.length < maxRetakes.value) retakePicks.value = [...picks, i];
}

function startRetake() {
  if (phase.value !== "review" || retakeUsed.value || !retakePicks.value.length)
    return;
  retakeUsed.value = true;
  const indices = [...retakePicks.value].sort((a, b) => a - b);
  retakePicks.value = [];
  runCapture(session, indices, true);
}

function continueToEdit() {
  if (phase.value === "review") phase.value = "edit";
}

function onEditorSave(result) {
  edit = result;
  setResult(null);
  uploaded = { main: null, raw: [] };
  saveSession();
}

// Alamat halaman pencarian (domain URL publik), untuk petunjuk di layar hasil.
const searchHost = computed(() => {
  try {
    return sessionResult.value?.url ? new URL(sessionResult.value.url).host : "";
  } catch {
    return "";
  }
});

/** Compose, lalu upload foto template + semua foto mentah, lalu buat sesi. Bisa diulang tanpa upload ganda. */
async function saveSession() {
  const my = session;
  phase.value = "processing";
  processError.value = "";
  try {
    if (!resultBlob.value) {
      processStep.value = "compose";
      const slotShots = edit.assignment.map((i) => shots[i]);
      setResult(
        await compose(edit.template, slotShots, {
          transforms: edit.transforms,
          filter: edit.filter,
        }),
      );
    }
    if (my !== session) return;

    processStep.value = "upload";
    if (!uploaded.main)
      uploaded.main = (await uploadPhoto(resultBlob.value)).id;
    uploadProgress.value = 1;
    for (let i = uploaded.raw.length; i < shots.length; i++) {
      const blob = await canvasToJpeg(shots[i]);
      uploaded.raw.push((await uploadPhoto(blob)).id);
      if (my !== session) return;
      uploadProgress.value = i + 2;
    }
    const res = await createSession(uploaded.main, uploaded.raw);
    const qr = res.url ? await makeQr(res.url) : "";
    if (my !== session) return;
    sessionResult.value = res;
    qrDataUrl.value = qr;
    serverDown.value = false;
    phase.value = "result";
  } catch (e) {
    console.error(e);
    if (my !== session) return;
    processError.value =
      processStep.value === "compose"
        ? "Foto gagal disusun. Silakan coba lagi."
        : uploadErrorMessage(e);
  }
}

// ---------- Layar tetap menyala (tablet) ----------

let wakeLock = null;

async function keepAwake() {
  if (
    !("wakeLock" in navigator) ||
    document.visibilityState !== "visible" ||
    wakeLock
  )
    return;
  try {
    wakeLock = await navigator.wakeLock.request("screen");
    wakeLock.addEventListener("release", () => (wakeLock = null));
  } catch {
    // Tidak didukung atau ditolak; atur "layar tidak pernah mati" di pengaturan tablet.
  }
}

function onVisibilityChange() {
  if (document.visibilityState === "visible") keepAwake();
}

// ---------- Panel operator ----------
// Keyboard: Ctrl+Shift+S. Layar sentuh: tahan judul di beranda selama 3 detik.
// Tidak ada tombol yang terlihat tamu.

const PANEL_HOLD_MS = 3000;
let holdTimer = 0;

function holdStart() {
  clearTimeout(holdTimer);
  holdTimer = setTimeout(() => (panelOpen.value = true), PANEL_HOLD_MS);
}

function holdEnd() {
  clearTimeout(holdTimer);
}

function onKey(e) {
  if (e.ctrlKey && e.shiftKey && e.code === "KeyS") {
    e.preventDefault();
    panelOpen.value = !panelOpen.value;
  } else if (e.key === "Escape" && panelOpen.value) {
    panelOpen.value = false;
  }
}

function closePanel() {
  panelOpen.value = false;
  checkServer();
}

function reloadApp() {
  location.reload();
}

onMounted(() => {
  window.addEventListener("keydown", onKey);
  document.addEventListener("visibilitychange", onVisibilityChange);
  keepAwake();
  startCamera();
  fetchTemplates();
  checkServer();
});

onBeforeUnmount(() => {
  window.removeEventListener("keydown", onKey);
  document.removeEventListener("visibilitychange", onVisibilityChange);
  wakeLock?.release();
  clearPhaseTimers();
  clearTimeout(holdTimer);
});
</script>

<template>
  <div class="app" :class="`phase-${phase}`">
    <!-- Satu elemen video untuk semua fase, supaya stream kamera tidak perlu dibuka ulang. -->
    <div v-show="showCamera" class="viewport" :style="viewportStyle">
      <video
        ref="videoEl"
        class="mirror"
        autoplay
        playsinline
        muted
        @loadedmetadata="onVideoMeta"
        @resize="onVideoMeta"
      ></video>
      <template v-if="phase === 'capture'">
        <div class="shot-label glass">
          {{ captureLabel.main }} <span>{{ captureLabel.sub }}</span>
        </div>
        <div v-if="countdown" class="countdown">
          <div :key="countdown" class="count">
            <svg viewBox="0 0 120 120" aria-hidden="true">
              <circle class="track" cx="60" cy="60" r="54" />
              <circle class="drain" cx="60" cy="60" r="54" />
            </svg>
            <span>{{ countdown }}</span>
          </div>
        </div>
        <div v-else-if="nextPose" class="next-pose">
          <span class="glass">{{ nextPoseText }}</span>
        </div>
      </template>
      <div class="flash" :class="{ on: flash }"></div>
    </div>

    <!-- ========== BERANDA ========== -->
    <section v-if="phase === 'home'" class="home">
      <div class="home-intro">
        <p class="eyebrow">{{ EVENT.eyebrow }}</p>
        <h1
          class="display"
          @pointerdown="holdStart"
          @pointerup="holdEnd"
          @pointerleave="holdEnd"
          @pointercancel="holdEnd"
        >
          <span v-for="line in EVENT.titleLines" :key="line">{{ line }}</span>
        </h1>
        <p class="lead muted">Photobox</p>

        <div v-if="cameraError" class="alert surface">
          <p>{{ cameraError }}</p>
          <button class="btn" :disabled="cameraStarting" @click="startCamera()">
            {{ cameraStarting ? "Membuka kamera…" : "Coba Lagi" }}
          </button>
        </div>
        <div v-else-if="templatesState === 'error'" class="alert surface">
          <p>Bingkai foto gagal dimuat.</p>
          <button class="btn" @click="fetchTemplates">Coba Lagi</button>
        </div>
        <p v-else-if="!canStart" class="muted loading">
          <span class="spinner"></span> Menyiapkan kamera…
        </p>
        <template v-else>
          <p v-if="notice" class="notice">{{ notice }}</p>
          <button class="btn big" @click="openCount">Mulai Foto</button>
          <p class="meta muted">
            {{ minShots }}–{{ MAX_SHOTS }} foto · bingkai bisa diganti setelah
            berfoto
          </p>
        </template>
      </div>

      <div v-if="canStart" class="home-frames">
        <p class="eyebrow">Pilihan bingkai</p>
        <div class="previews">
          <button
            v-for="t in homeTemplates"
            :key="t.id"
            class="preview"
            :class="{ selected: t.id === selectedTemplateId }"
            @click="selectedTemplateId = t.id"
          >
            <img :src="t.frame" :alt="t.name" class="frame-bg" />
            <span>{{ t.name }}</span>
          </button>
        </div>
      </div>

      <div v-if="serverDown" class="server-banner glass">
        <span class="dot"></span>
        <span>Server belum tersambung. Foto belum bisa disimpan.</span>
        <button class="btn small ghost" @click="checkServer">Coba Lagi</button>
      </div>
    </section>

    <!-- ========== PILIH JUMLAH FOTO ========== -->
    <section v-else-if="phase === 'count'" class="count-pick">
      <div class="count-card glass">
        <header class="count-head">
          <div>
            <p class="eyebrow">Sebelum mulai</p>
            <h2 class="title">Mau foto berapa kali?</h2>
            <p class="muted">Pilihan bingkai menyesuaikan jumlah fotomu.</p>
          </div>
          <TimerBadge
            :left="secondsLeft"
            :total="COUNT_SECONDS"
            label="Waktu memilih"
          />
        </header>
        <div class="count-grid">
          <button
            v-for="o in countOptions"
            :key="o.n"
            class="count-option"
            @click="chooseCount(o.n)"
          >
            <span class="count-num">{{ o.n }}</span>
            <span class="count-sub">foto</span>
            <span class="count-frames">{{ o.frames }} bingkai</span>
          </button>
        </div>
        <div class="count-footer">
          <button class="btn big ghost" @click="goHome">Kembali</button>
        </div>
      </div>
    </section>

    <!-- ========== TUTORIAL (bersiap) ========== -->
    <section v-else-if="phase === 'tutorial'" class="tutorial">
      <div class="tutorial-card glass">
        <p class="eyebrow">Sebelum mulai</p>
        <h2 class="title">Bersiap untuk {{ shotCount }} foto</h2>
        <ol class="steps">
          <li>
            <span class="num">1</span>
            <div>
              <b>Hitungan {{ SHOT_COUNTDOWN_SECONDS }} detik</b> sebelum setiap
              foto diambil.
            </div>
          </li>
          <li>
            <span class="num">2</span>
            <div>
              <b>Ganti gaya</b> di setiap foto supaya hasilnya bervariasi.
            </div>
          </li>
          <li>
            <span class="num">3</span>
            <div><b>Lihat ke kamera</b>, bukan ke layar.</div>
          </li>
          <li>
            <span class="num">4</span>
            <div>
              Kurang pas? Kamu boleh
              <b>mengulang maksimal {{ maxRetakes }} foto</b> setelah semua
              foto selesai.
            </div>
          </li>
          <li>
            <span class="num">5</span>
            <div>
              Lalu ada <b>{{ EDIT_SECONDS }} detik</b> untuk memilih bingkai,
              foto, dan filter. Setelah tersimpan, catat <b>kode 6 angka</b>
              untuk mencari fotomu di website.
            </div>
          </li>
        </ol>
        <div class="tutorial-footer">
          <div class="timer">
            <svg viewBox="0 0 120 120" aria-hidden="true">
              <circle class="track" cx="60" cy="60" r="54" />
              <circle
                class="progress"
                cx="60"
                cy="60"
                r="54"
                :style="{
                  strokeDashoffset:
                    339.3 * (1 - tutorialLeft / TUTORIAL_SECONDS),
                }"
              />
            </svg>
            <span>{{ tutorialLeft }}</span>
          </div>
          <button class="btn big" @click="skipTutorial">Saya Siap</button>
        </div>
      </div>
    </section>

    <!-- ========== SESI FOTO ========== -->
    <section
      v-else-if="phase === 'capture'"
      class="capture-bar"
      :style="viewportStyle"
    >
      <div class="thumbs" :style="{ '--n': shotCount }">
        <div
          v-for="(thumb, i) in thumbs"
          :key="i"
          class="thumb"
          :class="{
            current: i === shotIndex && !thumb,
            done: !!thumb,
            queued: captureMode === 'retake' && captureQueue.includes(i),
          }"
          :style="{ aspectRatio: videoAspect }"
        >
          <img v-if="thumb" :src="thumb" alt="" />
          <span v-else>{{ i + 1 }}</span>
        </div>
      </div>
      <button class="btn small ghost" @click="goHome">Batal</button>
    </section>

    <!-- ========== PILIH RETAKE ========== -->
    <section v-else-if="phase === 'review'" class="review">
      <header class="review-head">
        <div>
          <p class="eyebrow">Semua foto selesai</p>
          <h2 class="title">Mau mengulang beberapa foto?</h2>
          <p class="muted">
            Sentuh foto yang ingin diulang, maksimal {{ maxRetakes }}.
            Kesempatan ini hanya sekali.
          </p>
        </div>
        <TimerBadge
          :left="secondsLeft"
          :total="REVIEW_SECONDS"
          label="Waktu memilih"
        />
      </header>

      <div class="review-grid">
        <button
          v-for="(thumb, i) in thumbs"
          :key="i"
          class="review-item"
          :class="{ picked: retakePicks.includes(i) }"
          :disabled="
            !retakePicks.includes(i) && retakePicks.length >= maxRetakes
          "
          :style="{ aspectRatio: videoAspect }"
          @click="toggleRetake(i)"
        >
          <img :src="thumb" alt="" />
          <span class="review-num">{{ i + 1 }}</span>
          <span v-if="retakePicks.includes(i)" class="review-tag">Ulang</span>
        </button>
      </div>

      <div class="review-actions">
        <button
          class="btn big ghost"
          :disabled="!retakePicks.length"
          @click="startRetake"
        >
          Foto Ulang{{ retakePicks.length ? ` (${retakePicks.length})` : "" }}
        </button>
        <button class="btn big" @click="continueToEdit">Lanjut Edit</button>
      </div>
    </section>

    <!-- ========== EDIT ========== -->
    <EditorScreen
      v-else-if="phase === 'edit'"
      ref="editorRef"
      :templates="templates"
      :initial-template-id="selectedTemplateId"
      :shots="previewShots"
      :thumbs="thumbs"
      :seconds-left="secondsLeft"
      :seconds-total="EDIT_SECONDS"
      @save="onEditorSave"
    />

    <!-- ========== PROSES ========== -->
    <section v-else-if="phase === 'processing'" class="processing">
      <div v-if="!processError" class="progress-block">
        <span class="spinner big-spinner"></span>
        <p class="title">
          {{ processStep === "compose" ? "Menyusun foto" : "Menyimpan foto" }}
        </p>
        <template v-if="processStep === 'upload'">
          <div class="bar">
            <div
              :style="{ width: `${(uploadProgress / uploadTotal) * 100}%` }"
            ></div>
          </div>
          <p class="muted">{{ uploadProgress }} dari {{ uploadTotal }}</p>
        </template>
      </div>
      <div v-else class="alert surface wide">
        <img v-if="resultUrl" class="mini-result" :src="resultUrl" alt="" />
        <p>{{ processError }}</p>
        <div class="row">
          <button class="btn big" @click="saveSession">Coba Lagi</button>
          <button class="btn big ghost" @click="goHome">Batal</button>
        </div>
      </div>
    </section>

    <!-- ========== HASIL ========== -->
    <section v-else-if="phase === 'result'" class="result">
      <div class="result-photo">
        <img :src="resultUrl" alt="Hasil foto" />
      </div>
      <div class="side">
        <template v-if="qrDataUrl">
          <p class="eyebrow">Foto siap</p>
          <h2 class="title">Scan untuk mengunduh</h2>
          <div class="qr-card"><img :src="qrDataUrl" alt="Kode QR" /></div>
          <p class="muted">
            Foto berbingkai dan {{ previewShots.length }} foto asli<br />bisa
            diunduh lewat HP.
          </p>
          <div v-if="sessionResult?.code" class="code-card">
            <span class="code-label">Kode fotomu</span>
            <strong class="code">{{ formatCode(sessionResult.code) }}</strong>
            <span v-if="searchHost" class="code-hint">
              Cari fotomu kapan saja di <b>{{ searchHost }}</b>
            </span>
          </div>
        </template>
        <template v-else>
          <p class="eyebrow">Tersimpan</p>
          <h2 class="title">Fotomu sudah tersimpan</h2>
          <p class="muted">
            Link unduhan belum tersedia.<br />Minta operator menampilkan kode
            QR-nya nanti.
          </p>
          <div v-if="sessionResult?.code" class="code-card">
            <span class="code-label">Kode fotomu</span>
            <strong class="code">{{ formatCode(sessionResult.code) }}</strong>
          </div>
        </template>
        <button class="btn big" @click="goHome">Selesai</button>
        <div class="auto-return">
          <div class="bar thin">
            <div
              :style="{ width: `${(secondsLeft / RESULT_TIMEOUT_S) * 100}%` }"
            ></div>
          </div>
          <p class="muted">Kembali otomatis dalam {{ secondsLeft }} detik</p>
        </div>
      </div>
    </section>

    <OperatorPanel
      v-if="panelOpen"
      :devices="devices"
      :device-id="deviceId"
      :camera-error="cameraError"
      @select-camera="selectCamera"
      @restart-camera="startCamera()"
      @close="closePanel"
    />

    <div v-if="fatalError" class="fatal">
      <div class="alert surface">
        <p>{{ fatalError }}</p>
        <button class="btn big" @click="reloadApp">Muat Ulang</button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.app {
  height: 100%;
  position: relative;
}

section {
  height: 100%;
}

.row {
  display: flex;
  gap: 16px;
  justify-content: center;
  flex-wrap: wrap;
}

.alert {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: 18px;
  max-width: 560px;
  padding: 28px 32px;
  font-size: 1.25rem;
  line-height: 1.5;
}

.alert p {
  margin: 0;
}

.alert.wide {
  align-items: center;
  text-align: center;
}

/* ---------- Kamera ---------- */

.viewport {
  position: absolute;
  overflow: hidden;
  background: #000;
}

.phase-home .viewport,
.phase-tutorial .viewport {
  inset: 0;
}

.phase-home .viewport::after,
.phase-tutorial .viewport::after {
  content: "";
  position: absolute;
  inset: 0;
  pointer-events: none;
}

.phase-home .viewport::after {
  background: linear-gradient(
    90deg,
    rgba(12, 22, 18, 0.96) 0%,
    rgba(12, 22, 18, 0.85) 45%,
    rgba(12, 22, 18, 0.55) 100%
  );
}

.phase-tutorial .viewport::after {
  background: rgba(12, 22, 18, 0.55);
}

.phase-capture .viewport {
  top: 3vh;
  left: 50%;
  transform: translateX(-50%);
  width: min(94vw, calc(72vh * var(--ar)));
  aspect-ratio: var(--ar);
  border-radius: 20px;
  box-shadow: var(--shadow);
}

video {
  width: 100%;
  height: 100%;
  object-fit: cover;
  display: block;
}

.mirror {
  transform: scaleX(-1);
}

.shot-label {
  position: absolute;
  top: 20px;
  left: 20px;
  padding: 10px 18px;
  border-radius: 999px;
  font-size: 1.15rem;
  font-weight: 700;
  z-index: 2;
}

.shot-label span {
  font-weight: 500;
  color: var(--text-muted);
}

/*
 * Hitung mundur dan "Ganti gaya" sengaja di pinggir, bukan di tengah,
 * supaya tamu tetap bisa melihat pose dan wajahnya sendiri di preview.
 */
.countdown,
.next-pose {
  position: absolute;
  display: flex;
  pointer-events: none;
  /* Di atas lapisan flash, supaya tidak tertutup putih saat foto baru diambil. */
  z-index: 2;
}

.countdown {
  top: 20px;
  right: 20px;
}

.next-pose {
  left: 0;
  right: 0;
  bottom: 24px;
  justify-content: center;
}

.count {
  position: relative;
  width: min(20vh, 13vw);
  aspect-ratio: 1;
  display: flex;
  align-items: center;
  justify-content: center;
  border-radius: 50%;
  /* Latar tipis tanpa blur: angka tetap terbaca, kamera di belakangnya tetap terlihat. */
  background: rgba(12, 22, 18, 0.45);
  text-shadow: 0 2px 12px rgba(0, 0, 0, 0.5);
  animation: appear-count 0.25s ease-out;
}

.count svg {
  position: absolute;
  inset: 0;
  transform: rotate(-90deg);
}

.count span {
  font-size: min(10vh, 6.5vw);
  font-weight: 300;
  font-variant-numeric: tabular-nums;
  line-height: 1;
}

circle {
  fill: none;
  stroke-width: 3;
}

.track {
  stroke: rgba(244, 241, 234, 0.18);
}

.drain {
  stroke: var(--white);
  stroke-linecap: round;
  stroke-dasharray: 339.3;
  animation: drain 1s linear forwards;
}

@keyframes drain {
  to {
    stroke-dashoffset: 339.3;
  }
}

@keyframes appear-count {
  from {
    opacity: 0;
    transform: scale(0.94);
  }
}

.next-pose span {
  padding: 16px 32px;
  border-radius: 999px;
  font-size: clamp(1.6rem, 3vw, 2.4rem);
  font-weight: 600;
  letter-spacing: -0.01em;
}

.flash {
  position: absolute;
  inset: 0;
  background: #fff;
  opacity: 0;
  pointer-events: none;
  transition: opacity 0.4s ease-out;
  z-index: 1;
}

.flash.on {
  opacity: 1;
  transition: none;
}

/* ---------- Beranda ---------- */

.home {
  position: relative;
  display: grid;
  grid-template-columns: minmax(0, 1fr) minmax(0, 1.1fr);
  align-items: center;
  gap: 5vw;
  padding: 7vh 6vw;
}

.home-intro {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: 16px;
}

.home-intro .display {
  margin-top: 8px;
  font-size: clamp(4rem, 6.8vw, 8rem);
}

.home-intro .display span {
  display: block;
  white-space: nowrap;
}

.lead {
  margin: 0 0 32px;
  font-size: clamp(1.3rem, 2vw, 1.8rem);
  font-weight: 400;
  letter-spacing: 0.02em;
}

.meta {
  margin: 4px 0 0;
  font-size: 1.05rem;
}

.loading {
  font-size: 1.2rem;
}

.notice {
  margin: 0;
  padding: 12px 16px;
  border-left: 3px solid var(--gold);
  background: var(--gold-soft);
  border-radius: 4px;
  font-size: 1.1rem;
}

.home-frames {
  display: flex;
  flex-direction: column;
  gap: 18px;
  min-width: 0;
}

.previews {
  display: flex;
  gap: 18px;
  overflow-x: auto;
  padding-bottom: 4px;
}

.preview {
  flex: none;
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: 12px;
  padding: 12px;
  border-radius: var(--radius);
  border: 1px solid var(--line);
  background: rgba(19, 33, 27, 0.7);
  font-size: 1.05rem;
  font-weight: 600;
  transition:
    border-color 0.15s,
    background 0.15s;
}

.preview.selected {
  border-color: var(--gold);
  background: rgba(201, 164, 92, 0.1);
}

.preview img {
  height: 46vh;
  border-radius: 6px;
}

.server-banner {
  position: absolute;
  left: 6vw;
  bottom: 4vh;
  display: flex;
  align-items: center;
  gap: 14px;
  padding: 8px 8px 8px 20px;
  border-radius: 999px;
  font-size: 1rem;
}

.dot {
  width: 10px;
  height: 10px;
  border-radius: 50%;
  background: var(--red);
  box-shadow: 0 0 0 4px rgba(163, 58, 55, 0.25);
}

/* ---------- Pilih jumlah foto ---------- */

.count-pick {
  position: relative;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 5vh 5vw;
}

.count-card {
  width: min(1040px, 100%);
  padding: 44px 52px;
  border-radius: 24px;
  display: flex;
  flex-direction: column;
  gap: 32px;
}

.count-head {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 24px;
}

.count-head .title {
  margin: 10px 0 8px;
}

.count-head p.muted {
  margin: 0;
  font-size: 1.15rem;
}

.count-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(150px, 1fr));
  gap: 16px;
}

.count-option {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 2px;
  padding: 22px 12px 18px;
  border-radius: 18px;
  border: 1px solid var(--line);
  background: rgba(19, 33, 27, 0.7);
  transition:
    border-color 0.15s,
    background 0.15s,
    transform 0.12s;
}

.count-option:active {
  transform: scale(0.97);
  border-color: var(--gold);
  background: rgba(201, 164, 92, 0.12);
}

.count-num {
  font-size: clamp(3rem, 5vw, 4.2rem);
  font-weight: 600;
  line-height: 1;
  color: var(--gold);
  font-variant-numeric: tabular-nums;
}

.count-sub {
  font-size: 1.2rem;
  font-weight: 600;
}

.count-frames {
  margin-top: 6px;
  font-size: 0.95rem;
  color: var(--text-muted);
}

.count-footer {
  display: flex;
  justify-content: flex-start;
}

/* ---------- Tutorial ---------- */

.tutorial {
  position: relative;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 5vh 5vw;
}

.tutorial-card {
  width: min(880px, 100%);
  padding: 48px 56px;
  border-radius: 24px;
}

.tutorial-card .title {
  margin: 10px 0 32px;
}

.steps {
  margin: 0;
  padding: 0;
  list-style: none;
  display: flex;
  flex-direction: column;
  gap: 22px;
  font-size: clamp(1.15rem, 1.7vw, 1.45rem);
  line-height: 1.45;
  color: var(--text-muted);
}

.steps li {
  display: flex;
  align-items: center;
  gap: 20px;
}

.steps b {
  color: var(--text);
  font-weight: 600;
}

.num {
  flex: none;
  width: 44px;
  height: 44px;
  display: flex;
  align-items: center;
  justify-content: center;
  border-radius: 50%;
  border: 1px solid var(--gold);
  color: var(--gold);
  font-size: 1.1rem;
  font-weight: 700;
}

.tutorial-footer {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 32px;
  margin-top: 40px;
  padding-top: 32px;
  border-top: 1px solid var(--line);
}

.timer {
  position: relative;
  width: 96px;
  height: 96px;
  display: flex;
  align-items: center;
  justify-content: center;
}

.timer svg {
  position: absolute;
  inset: 0;
  transform: rotate(-90deg);
}

.timer span {
  font-size: 2rem;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
}

.timer .progress {
  stroke: var(--gold);
  stroke-linecap: round;
  stroke-dasharray: 339.3;
  transition: stroke-dashoffset 1s linear;
}

/* ---------- Bar sesi foto ---------- */

.capture-bar {
  position: absolute;
  inset: auto 0 0 0;
  height: auto;
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 24px;
  padding: 0 3vw 3vh;
}

/* Semua thumbnail (maksimal 8) selalu muat: tinggi maksimal 10vh, tapi menyusut jika layar sempit. */
.thumbs {
  display: grid;
  grid-auto-flow: column;
  grid-auto-columns: minmax(0, 1fr);
  gap: 8px;
  width: min(
    calc(100vw - 6vw - 140px),
    calc(10vh * var(--ar) * var(--n, 8) + (var(--n, 8) - 1) * 8px)
  );
  min-width: 0;
}

.thumb {
  width: 100%;
  display: flex;
  align-items: center;
  justify-content: center;
  overflow: hidden;
  border-radius: 8px;
  border: 1px solid var(--line);
  background: var(--surface);
  font-size: 1.1rem;
  font-weight: 600;
  color: var(--text-muted);
  transition: border-color 0.2s;
}

.thumb.current {
  border-color: var(--gold);
  color: var(--gold);
}

.thumb.done {
  border-color: transparent;
}

.thumb img {
  width: 100%;
  height: 100%;
  object-fit: cover;
  animation: fade-in 0.35s ease-out;
}

@keyframes fade-in {
  from {
    opacity: 0;
  }
}

.thumb.queued:not(.done) {
  border-style: dashed;
  border-color: var(--gold);
}

/* ---------- Pilih retake ---------- */

.review {
  display: flex;
  flex-direction: column;
  gap: 3vh;
  padding: 5vh 5vw;
}

.review-head {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 24px;
}

.review-head .title {
  margin: 8px 0 10px;
}

.review-head p.muted {
  margin: 0;
  font-size: 1.15rem;
}

.review-grid {
  flex: 1;
  min-height: 0;
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  align-content: center;
  gap: 16px;
}

.review-item {
  position: relative;
  max-height: 30vh;
  width: 100%;
  padding: 0;
  overflow: hidden;
  border-radius: 12px;
  border: 3px solid transparent;
  background: var(--surface);
  transition:
    border-color 0.15s,
    opacity 0.15s,
    transform 0.12s;
}

.review-item:active {
  transform: scale(0.98);
}

.review-item img {
  width: 100%;
  height: 100%;
  object-fit: cover;
  display: block;
}

.review-item.picked {
  border-color: var(--gold);
}

.review-item.picked img {
  opacity: 0.55;
}

.review-item:disabled {
  opacity: 0.4;
}

.review-num {
  position: absolute;
  top: 10px;
  left: 10px;
  min-width: 30px;
  padding: 2px 8px;
  border-radius: 999px;
  background: rgba(12, 22, 18, 0.7);
  font-size: 0.95rem;
  font-weight: 700;
}

.review-tag {
  position: absolute;
  inset: 0;
  display: flex;
  align-items: center;
  justify-content: center;
  font-size: 1.4rem;
  font-weight: 700;
  letter-spacing: 0.04em;
}

.review-actions {
  display: flex;
  justify-content: flex-end;
  gap: 16px;
  flex-wrap: wrap;
}

/* ---------- Kode foto di layar hasil ---------- */

.code-card {
  display: flex;
  flex-direction: column;
  gap: 4px;
  padding: 14px 20px;
  border-radius: 14px;
  border: 1px solid var(--gold);
  background: var(--gold-soft);
}

.code-label {
  font-size: 0.8rem;
  font-weight: 700;
  letter-spacing: 0.16em;
  text-transform: uppercase;
  color: var(--gold);
}

.code {
  font-size: clamp(2.4rem, 4.5vw, 3.6rem);
  font-weight: 700;
  letter-spacing: 0.14em;
  font-variant-numeric: tabular-nums;
  line-height: 1.1;
}

.code-hint {
  color: var(--text-muted);
  font-size: 1rem;
}

/* ---------- Proses ---------- */

.processing {
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 5vh 5vw;
}

.progress-block {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 20px;
  width: min(480px, 100%);
}

.progress-block p {
  margin: 0;
}

.big-spinner {
  font-size: 3.5rem;
}

.bar {
  width: 100%;
  height: 6px;
  border-radius: 999px;
  background: var(--line);
  overflow: hidden;
}

.bar.thin {
  height: 3px;
}

.bar > div {
  height: 100%;
  border-radius: inherit;
  background: var(--gold);
  transition: width 0.4s ease;
}

.mini-result {
  max-height: 28vh;
  border-radius: 8px;
}

/* ---------- Hasil ---------- */

.result {
  display: grid;
  grid-template-columns: minmax(0, 1.3fr) minmax(0, 1fr);
  gap: 5vw;
  align-items: center;
  padding: 5vh 5vw;
}

.result-photo {
  height: 90vh;
  min-width: 0;
  display: flex;
  align-items: center;
  justify-content: center;
}

.result-photo img {
  max-width: 100%;
  max-height: 100%;
  border-radius: 10px;
  box-shadow: var(--shadow);
}

.side {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: 16px;
}

.side p {
  margin: 0;
  font-size: 1.15rem;
  line-height: 1.5;
}

.side .title {
  margin-bottom: 8px;
}

.qr-card {
  width: min(28vw, 44vh);
  aspect-ratio: 1;
  padding: 18px;
  background: var(--white);
  border-radius: 20px;
}

.qr-card img {
  width: 100%;
  height: 100%;
  display: block;
}

.side .btn {
  margin-top: 12px;
}

.auto-return {
  width: 100%;
  max-width: 320px;
  display: flex;
  flex-direction: column;
  gap: 10px;
  margin-top: 8px;
}

.auto-return p {
  font-size: 0.95rem;
}

.auto-return .bar > div {
  background: var(--text-muted);
  transition: width 1s linear;
}

/* ---------- Error fatal ---------- */

.fatal {
  position: fixed;
  inset: 0;
  z-index: 100;
  display: flex;
  align-items: center;
  justify-content: center;
  background: var(--bg);
}

/* ---------- Responsif: layar tegak (tablet portrait) ---------- */

@media (max-aspect-ratio: 1/1) {
  .home {
    grid-template-columns: minmax(0, 1fr);
    align-content: center;
    gap: 6vh;
    padding: 6vh 7vw;
  }

  .phase-home .viewport::after {
    background: rgba(12, 22, 18, 0.82);
  }

  .home-intro .display {
    font-size: clamp(3rem, 11vw, 7rem);
  }

  .lead {
    margin-bottom: 20px;
  }

  .preview img {
    height: 26vh;
  }

  .server-banner {
    left: 50%;
    transform: translateX(-50%);
    white-space: nowrap;
  }

  .phase-capture .viewport {
    top: 10vh;
  }

  .count {
    width: 22vw;
  }

  .count span {
    font-size: 11vw;
  }

  .capture-bar {
    flex-direction: column;
    gap: 16px;
    padding-bottom: 4vh;
  }

  .thumbs {
    width: 94vw;
  }

  .review-head,
  .count-head {
    flex-direction: column;
  }

  .review-grid {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }

  .review-item {
    max-height: 18vh;
  }

  .review-actions {
    justify-content: stretch;
  }

  .review-actions .btn {
    flex: 1;
  }

  .result {
    grid-template-columns: minmax(0, 1fr);
    grid-template-rows: minmax(0, 1fr) auto;
    gap: 3vh;
    padding: 4vh 6vw;
  }

  .result-photo {
    height: 100%;
    min-height: 0;
  }

  .side {
    align-items: center;
    text-align: center;
  }

  .qr-card {
    width: min(42vw, 26vh);
  }

  .auto-return {
    align-self: center;
  }
}

/* ---------- Responsif: layar kecil ---------- */

@media (max-width: 760px) {
  .tutorial {
    padding: 4vh 4vw;
  }

  .tutorial-card,
  .count-card {
    padding: 28px 24px;
  }

  .tutorial-footer {
    flex-direction: column-reverse;
    align-items: stretch;
  }

  .timer {
    align-self: center;
  }

  .btn.big {
    min-width: 0;
    width: 100%;
    padding: 0 24px;
    font-size: 1.3rem;
  }

  .shot-label {
    top: 12px;
    left: 12px;
    font-size: 1rem;
  }

  .alert {
    padding: 22px;
    font-size: 1.1rem;
  }
}

/* Layar pendek (tablet landscape kecil). */
@media (max-height: 700px) and (min-aspect-ratio: 1/1) {
  .home {
    padding: 5vh 5vw;
  }

  .lead {
    margin-bottom: 16px;
  }

  .tutorial-card {
    padding: 28px 36px;
  }

  .steps {
    gap: 14px;
  }

  .tutorial-footer {
    margin-top: 24px;
    padding-top: 20px;
  }
}
</style>
