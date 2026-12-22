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
  resetMockSubscriptions,
  resetMockWebhooks,
} from '@scalenderplus/api-client/mocks'
/**
 * `/config.json` is served by `web` (not part of the API); in mock mode the badge shows "mock".
 * `localStorage['scal.mock.brand']` (JSON) is served as its `brand`, so the mocked e2e suite can
 * check white-label branding with an init script.
 */
function mockConfig() {
  let brand: unknown = undefined
  try {
    brand = JSON.parse(localStorage.getItem('scal.mock.brand') ?? 'null') ?? undefined
  } catch {
    // Missing or malformed: no brand, the edition defaults apply.
  }
  return { environment: 'mock', emailEnabled: true, brand }
}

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
  http.get('/config.json', () => HttpResponse.json(mockConfig())),
  ...handlers,
)

export async function startMockWorker() {
  resetMockAuth(initialSession())
  resetMockGroups()
  resetMockCalendars()
  resetMockFeeds()
  resetMockImports()
  resetMockAdmin()
  resetMockSubscriptions()
  resetMockWebhooks()
  await worker.start({ onUnhandledFrame: 'bypass', quiet: true })
}
