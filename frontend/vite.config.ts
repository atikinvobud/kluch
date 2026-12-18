import { defineConfig } from 'vitest/config'
import vue from '@vitejs/plugin-vue'
import tailwind from '@tailwindcss/vite'

export default defineConfig({
  plugins: [vue(), tailwind()],
  build: { chunkSizeWarningLimit: 700 },
  test: { include: ['src/**/*.test.ts'] },
})
