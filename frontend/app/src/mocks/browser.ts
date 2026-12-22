import { http, HttpResponse } from 'msw'
import { setupWorker } from 'msw/browser'
import {
  handlers,
  resetMockAdmin,
  resetMockAuth,
  resetMockCalendars,
  resetMockFeeds,
  resetMockGroups,
  resetMockImports,
} from '@scalenderplus/api-client/mocks'
import type { AppConfig } from '@/config'

/** `/config.json` is served by `web` (not part of the API); in mock mode the badge shows "mock". */
const mockConfig: AppConfig = { environment: 'mock', emailEnabled: true }

/**
 * Starting session of mock mode: signed in, unless `localStorage['scal.mock.session']` says
 * `signed-out` or `admin` (an admin with two-factor authentication); the mocked e2e suite sets it
 * with an init script.
 */
function initialSession() {
  try {
    const value = localStorage.getItem('scal.mock.session')
    if (value === 'signed-out') return { signedIn: false }
    if (value === 'admin') return { user: { isAdmin: true, twoFactorEnabled: true } }
  } catch {
    // No storage: signed in.
  }
  return {}
}

export const worker = setupWorker(
  http.get('/config.json', () => HttpResponse.json(mockConfig)),
  ...handlers,
)

export async function startMockWorker() {
  resetMockAuth(initialSession())
  resetMockGroups()
  resetMockCalendars()
  resetMockFeeds()
  resetMockImports()
  resetMockAdmin()
  await worker.start({ onUnhandledFrame: 'bypass', quiet: true })
}
