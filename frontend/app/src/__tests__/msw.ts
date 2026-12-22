import { afterAll, afterEach, beforeAll } from 'vitest'
import { setupServer } from 'msw/node'
import {
  handlers,
  resetMockAccount,
  resetMockAdmin,
  resetMockApiTokens,
  resetMockAttendees,
  resetMockAppPasswords,
  resetMockAuth,
  resetMockBookings,
  resetMockCalDavAccounts,
  resetMockBrands,
  resetMockCalendars,
  resetMockDataExport,
  resetMockFeeds,
  resetMockGroups,
  resetMockImports,
  resetMockSubscriptions,
  resetMockNotifications,
  resetMockReminders,
  resetMockWebhooks,
  resetMockWebImports,
  resetMockOrganizations,
} from '@scalenderplus/api-client/mocks'

/**
 * MSW for Vitest with the shared API handlers; call in a spec file's top level. The stateful auth
 * mocks start signed in (groups and invites as in `mockGroups`); `resetMockAuth({ signedIn: false })` in a test starts signed out.
 */
export function useMockApi() {
  const server = setupServer(...handlers)
  beforeAll(() => server.listen({ onUnhandledFrame: 'error' }))
  afterEach(() => {
    server.resetHandlers()
    resetMockAuth()
    resetMockApiTokens()
    resetMockGroups()
    resetMockOrganizations()
    resetMockCalendars()
    resetMockBookings()
    resetMockAccount()
    resetMockDataExport()
    resetMockFeeds()
    resetMockAppPasswords()
    resetMockCalDavAccounts()
    resetMockImports()
    resetMockAdmin()
    resetMockSubscriptions()
    resetMockAttendees()
    resetMockNotifications()
    resetMockReminders()
    resetMockWebhooks()
    resetMockWebImports()
    resetMockBrands()
  })
  afterAll(() => server.close())
  return server
}
