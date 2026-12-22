import type { Page } from '@playwright/test'

/**
 * Inputs the stateful MSW auth mocks accept (frontend/packages/api-client/src/mocks/auth.ts,
 * `mockCredentials`); duplicated here because e2e does not depend on the frontend workspace.
 */
export const mock = {
  email: 'mia@example.test',
  password: 'correct-horse-42',
  twoFactorEmail: 'two-factor@example.test',
  rateLimitedEmail: 'limited@example.test',
  totpCode: '123456',
  recoveryCode: 'ABCDE-12345',
  linkToken: 'mock-link-token',
  userId: '0192f2c4-0000-7000-8000-000000000001',
} as const

/**
 * Groups of the stateful MSW group mocks (frontend/packages/api-client/src/mocks/groups.ts): the
 * mock user owns "FC Lions" (members Adam admin, Max member, Vic viewer) and is a member of
 * "Book club"; `inviteToken` is a link to "Choir". Mock state lives in the page: a reload resets it.
 */
export const groups = {
  lions: '0192f2c4-0000-7000-8000-000000000101',
  bookClub: '0192f2c4-0000-7000-8000-000000000102',
  choir: '0192f2c4-0000-7000-8000-000000000103',
  adam: '0192f2c4-0000-7000-8000-000000000002',
  max: '0192f2c4-0000-7000-8000-000000000003',
  vic: '0192f2c4-0000-7000-8000-000000000004',
  inviteToken: 'mock-invite-token',
  /** Creating a group with this name: 402, trial Pro owns 10 of 10 groups. */
  limitName: 'One group too many',
  /** Inviting this address to "FC Lions": 402, 15 of 15 members on Free. */
  fullEmail: 'full@example.com',
} as const

/** Secrets of the website links the MSW embed mocks always know (`mockEmbedTokens` in mocks/embed.ts). */
export const embedTokens = {
  read: 'mockEmbedRead'.padEnd(43, 'x'),
  busy: 'mockEmbedBusy'.padEnd(43, 'x'),
} as const

/**
 * Organizations of the stateful MSW mocks (frontend/packages/api-client/src/mocks/organizations.ts):
 * the mock user owns "Lions Association" (Team; Adam is an admin), which pays for `juniors`.
 */
export const organizations = {
  lions: '0192f2c4-0000-7000-8000-000000000601',
  juniors: '0192f2c4-0000-7000-8000-000000000611',
} as const

/** Mock mode starts signed in; this makes every page load of `page` start signed out. */
export async function startSignedOut(page: Page) {
  await page.addInitScript(() => localStorage.setItem('scal.mock.session', 'signed-out'))
}

/** Makes every page load of `page` start as an admin of the instance with two-factor authentication. */
export async function startAsAdmin(page: Page) {
  await page.addInitScript(() => localStorage.setItem('scal.mock.session', 'admin'))
}

/** The mock booking page is shown in the brand "Studio Mia" (packages/api-client/src/mocks/brands.ts). */
export async function useBookingBrand(page: Page) {
  await page.addInitScript(() => localStorage.setItem('scal.mock.booking-brand', 'on'))
}

/**
 * Calendars of the stateful MSW calendar mocks (frontend/packages/api-client/src/mocks/calendars.ts):
 * the mock user owns "FC Lions – Club" (group calendar, a grant to Eve: edit), "Mia" (personal),
 * reads "Book club" and owns the frozen "Old team" (a grant to Adam: edit).
 */
export const calendars = {
  lions: '0192f2c4-0000-7000-8000-000000000301',
  mia: '0192f2c4-0000-7000-8000-000000000302',
  bookClub: '0192f2c4-0000-7000-8000-000000000303',
  frozen: '0192f2c4-0000-7000-8000-000000000305',
  eve: '0192f2c4-0000-7000-8000-000000000005',
  planLimitName: 'Over the limit',
} as const

/** The booking page and appointment of the MSW booking mocks (frontend/packages/api-client/src/mocks/bookings.ts). */
export const booking = {
  pageId: '0192f2c4-0000-7000-8000-000000000801',
  slug: 'first-call',
  token: 'mock-booking-token',
} as const

/** The page for registrations of the same mocks: approval, 12 places and a waiting list; `full` is a full date. */
export const workshop = {
  pageId: '0192f2c4-0000-7000-8000-000000000802',
  slug: 'pottery',
  token: 'mock-registration-3',
  full: '0192f2c4-0000-7000-8000-000000000912',
} as const

/**
 * Web page imports of the MSW mocks (frontend/packages/api-client/src/mocks/webImports.ts):
 * "League fixtures" of "FC Lions – Club" with three entries that wait for approval.
 */
export const webImports = {
  fixtures: '0192f2c4-0000-7000-8000-000000000701',
} as const
export const approvals = {
  created: '0192f2c4-0000-7000-8000-000000000721',
} as const

/**
 * Feed links and share links of the stateful MSW feed mocks
 * (frontend/packages/api-client/src/mocks/feeds.ts): the aggregate link "iPhone", a calendar link
 * of "FC Lions – Club" that a password reset broke (`needsNewLink`) and the share link "Club
 * website". `trainingEvent` is the seeded "Training" on 2026-11-02 (target of `/e/{id}` links).
 */
export const feeds = {
  token: '0192f2c4-0000-7000-8000-000000000701',
  resetToken: '0192f2c4-0000-7000-8000-000000000702',
  shareLink: '0192f2c4-0000-7000-8000-000000000711',
  trainingEvent: '0192f2c4-0000-7000-8000-000000000401',
} as const
