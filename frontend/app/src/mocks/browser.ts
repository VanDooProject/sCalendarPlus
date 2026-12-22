import { http, HttpResponse } from 'msw'
import { setupWorker } from 'msw/browser'
import {
  handlers,
  mockNewUser,
  mockSharedCalendarBlocker,
  mockSoleOwnerBlocker,
  resetMockAccount,
  resetMockAdmin,
  mockBookings,
  mockBrand,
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

/**
 * `localStorage['scal.mock.scenario'] = 'new-user'` starts as a brand-new account (no calendars,
 * groups or feed links: the onboarding checklist's starting point).
 */
function newUserScenario() {
  try {
    return localStorage.getItem('scal.mock.scenario') === 'new-user'
  } catch {
    return false
  }
}

/**
 * `localStorage['scal.mock.account'] = 'blocked'` (mocked e2e init script): the mock user owns a
 * group alone and shares a calendar, so deleting the account is blocked.
 */
function accountBlocked() {
  try {
    return localStorage.getItem('scal.mock.account') === 'blocked'
  } catch {
    return false
  }
}

/** `localStorage['scal.mock.booking-brand']`: the booking page uses the mock brand. */
function brandBookingPage() {
  try {
    if (localStorage.getItem('scal.mock.booking-brand') === null) return
  } catch {
    return
  }
  for (const { page } of mockBookings.pages) page.brandId = mockBrand.id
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
  resetMockAccount(
    accountBlocked() ? { blockers: [mockSoleOwnerBlocker, mockSharedCalendarBlocker] } : {},
  )
  resetMockImports()
  resetMockAdmin()
  resetMockSubscriptions()
  resetMockWebhooks()
  if (newUserScenario()) mockNewUser()
  brandBookingPage()
  await worker.start({ onUnhandledFrame: 'bypass', quiet: true })
}
