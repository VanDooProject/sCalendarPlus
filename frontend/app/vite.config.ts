/// <reference types="vitest/config" />
import { fileURLToPath, URL } from 'node:url'
import { defineConfig, searchForWorkspaceRoot } from 'vite'
import vue from '@vitejs/plugin-vue'
import tailwindcss from '@tailwindcss/vite'
import vueI18n from '@intlify/unplugin-vue-i18n/vite'
import { msw } from 'msw/vite'

// Same-origin in every environment: in dev Vite proxies backend paths to the api (port 5080),
// in production the `web` container (Caddy) does.
const apiTarget = process.env.API_PROXY_TARGET ?? 'http://localhost:5080'
// Same list as the `@api` matcher in deploy/caddy/web.Caddyfile.
const proxiedPaths = ['/api', '/ical', '/dav', '/.well-known', '/health', '/openapi']

// `--mode mock` (`pnpm dev:mock`): no backend; MSW intercepts requests in the browser with the
// shared handlers from @scalenderplus/api-client/mocks. The plugin serves the service worker
// script; it is not part of normal builds.
export default defineConfig(({ mode }) => ({
  plugins: [
    vue(),
    tailwindcss(),
    // Precompiles the locale JSON: the runtime-only vue-i18n build ships no message compiler
    // (smaller, and no runtime code generation under the strict CSP). Vitest uses the full build
    // and the plain JSON (the i18n tests read the files as written).
    ...(process.env.VITEST
      ? []
      : [
          vueI18n({
            include: [fileURLToPath(new URL('./src/locales/**', import.meta.url))],
            runtimeOnly: true,
            strictMessage: true,
            escapeHtml: false,
          }),
        ]),
    ...(mode === 'mock' ? [msw({ mode: 'worker-only' })] : []),
  ],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
  build: {
    // License texts of all bundled packages, served next to the app (most licenses require shipping them).
    license: { fileName: 'third-party-licenses.md' },
  },
  server: {
    port: 5173,
    strictPort: true,
    proxy: Object.fromEntries(proxiedPaths.map((path) => [path, { target: apiTarget }])),
    // Vitest also reads the Caddyfile (the CSP test checks its style hashes against reka-ui).
    ...(process.env.VITEST
      ? {
          fs: {
            allow: [
              searchForWorkspaceRoot(process.cwd()),
              fileURLToPath(new URL('../../deploy/caddy', import.meta.url)),
            ],
          },
        }
      : {}),
  },
  test: {
    environment: 'jsdom',
    include: ['src/**/*.spec.ts'],
    setupFiles: ['src/__tests__/setup.ts'],
  },
}))
