import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// Dev: the UI on :5173, /api goes to chat-gateway (default http://localhost:5100) — one origin, as behind nginx in compose.
const gateway = process.env.GATEWAY_URL || 'http://localhost:5100'
export default defineConfig({
  plugins: [react()],
  build: { outDir: 'dist' },
  server: { proxy: { '/api': { target: gateway, changeOrigin: true } } },
})
