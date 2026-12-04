import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'

// Build terpisah untuk editor tamu, disajikan di port publik di bawah /g/.
// Dipisah dari aplikasi admin supaya port publik tidak pernah menyajikan kode aplikasi kiosk.
// Halaman dibuka lewat /e/{sesi}; server mengirim wwwroot/g/guest.html.
export default defineConfig({
  plugins: [vue()],
  base: '/g/',
  build: {
    outDir: '../server/wwwroot/g',
    emptyOutDir: true,
    rollupOptions: { input: 'guest.html' },
  },
})
