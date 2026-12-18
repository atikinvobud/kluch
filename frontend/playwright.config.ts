import { defineConfig } from '@playwright/test'

export default defineConfig({
  testDir: 'tests',
  timeout: 45_000,
  workers: 1,
  use: {
    baseURL: process.env.KLUCHNIK_URL ?? 'http://localhost:8080',
    channel: process.env.PLAYWRIGHT_CHANNEL === 'msedge' ? 'msedge' : undefined,
    launchOptions: { args: ['--no-proxy-server'] },
    trace: 'retain-on-failure',
  },
})

