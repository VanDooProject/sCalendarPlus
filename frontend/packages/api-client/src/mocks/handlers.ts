import { createOpenApiHttp } from 'openapi-msw'
import type { paths } from '../schema'
import { accountHandlers } from './account'
import { adminHandlers } from './admin'
import { apiTokenHandlers } from './apiTokens'
import { attendeeHandlers } from './attendees'
import { authHandlers, mockAuth, sessionGuard } from './auth'
import { availabilityHandlers } from './availability'
import { bookingHandlers } from './bookings'
import { billingHandlers } from './billing'
import { calendarHandlers, mockCalendars } from './calendars'
import { dataExportHandlers } from './dataExport'
import { brandHandlers } from './brands'
import { entitlementHandlers } from './entitlements'
import { embedHandlers } from './embed'
import { historyHandlers } from './history'
import { eventHandlers } from './events'
import { appPasswordHandlers } from './appPasswords'
import { caldavAccountHandlers } from './caldavAccounts'
import { feedHandlers, mockFeeds } from './feeds'
import { groupHandlers, mockGroups } from './groups'
import { organizationHandlers } from './organizations'
import { importHandlers } from './imports'
import { subscriptionHandlers } from './subscriptions'
import { notificationHandlers } from './notifications'
import { reminderHandlers } from './reminders'
import { webhookHandlers } from './webhooks'
import { overrideHandlers } from './overrides'
import { webImportHandlers } from './webImports'

export { mockApiTokens, resetMockApiTokens } from './apiTokens'
export {
  mockAccount,
  mockSharedCalendarBlocker,
  mockSoleOwnerBlocker,
  resetMockAccount,
  type MockAccountState,
} from './account'
export {
  mockAbuseReport,
  mockPageAbuseReport,
  mockAdminOrganization,
  mockAdmin,
  mockReportableUrl,
  mockSecondAbuseReport,
  mockSpammer,
  mockSuspendedUser,
  resetMockAdmin,
  type MockAdminState,
} from './admin'
export {
  mockAuth,
  mockCredentials,
  mockProblem,
  mockUser,
  resetMockAuth,
  type MockAuthState,
} from './auth'
export { mockBilling } from './billing'
export {
  mockBrand,
  mockBrands,
  mockOrganizationBrand,
  resetMockBrands,
  type MockBrandsState,
} from './brands'
export {
  mockBooking,
  mockBookingPage,
  mockWorkshopPage,
  mockBookings,
  mockBookingToken,
  mockRemoteCalendar,
  resetMockBookings,
  type MockBookingsState,
} from './bookings'
export {
  mockBusyCalendar,
  mockBusyEvent,
  mockCalendar,
  mockCalendars,
  mockEvent,
  mockFrozenCalendar,
  mockGrant,
  mockHiddenCalendarId,
  mockPersonalCalendar,
  mockPlanLimitName,
  mockCalendarEtag,
  mockOccurrences,
  mockReadOnlyCalendar,
  mockSeries,
  mockResolveWallTime,
  resetMockCalendars,
  type MockCalendarsState,
} from './calendars'
export { mockDataExport, resetMockDataExport } from './dataExport'
export { mockEntitlements } from './entitlements'
export { mockAttendees, resetMockAttendees } from './attendees'
export {
  mockNotifications,
  resetMockNotifications,
  type MockNotificationsState,
} from './notifications'
export { mockReminders, resetMockReminders } from './reminders'
export { mockAppPassword, mockAppPasswords, resetMockAppPasswords } from './appPasswords'
export {
  mockCalDavAccount,
  mockCalDavAccounts,
  mockCalDavLink,
  mockRemoteCalendars,
  resetMockCalDavAccounts,
} from './caldavAccounts'
export { mockEmbedTokens } from './embed'
export { mockHistory } from './history'
export { mockConflictTitle } from './events'
export {
  mockFeedToken,
  mockFeeds,
  mockResetFeedToken,
  mockShareLink,
  resetMockFeeds,
  type MockFeedsState,
} from './feeds'
export { mockIcsReport, mockImports, resetMockImports } from './imports'
export { mockSubscription, mockSubscriptions, resetMockSubscriptions } from './subscriptions'
export { mockRuleDates } from './recurrence'
export { mockWebhookId, mockWebhooks, resetMockWebhooks } from './webhooks'
export {
  mockOrganization,
  mockOrganizationGroup,
  mockOrganizations,
  resetMockOrganizations,
  type MockOrganizationsState,
} from './organizations'
export { mockExplain, mockOverrideLimit } from './overrides'
export {
  mockApprovals,
  mockWebImport,
  mockWebImports,
  resetMockWebImports,
  type MockWebImportsState,
} from './webImports'
export {
  mockFullGroupEmail,
  mockGroup,
  mockGroupLimitName,
  mockGroups,
  mockInvite,
  mockInvitedGroup,
  mockInviteTokens,
  mockMemberGroup,
  mockMembers,
  resetMockGroups,
  type MockGroupsState,
} from './groups'

/**
 * Turns the (freshly reset) mock state into a brand-new account: no calendars, events, feed links
 * or share links, and a member of no group (the groups of others stay, so invite links still
 * work). The onboarding checklist starts from here (mock mode: `localStorage['scal.mock.scenario']
 * = 'new-user'`).
 */
export function mockNewUser(): void {
  Object.assign(mockCalendars, {
    calendars: [],
    events: [],
    series: [],
    grants: [],
    prefs: {},
    versions: {},
    overrides: {},
  })
  mockGroups.groups = mockGroups.groups.filter(
    (g) => !g.members.some((m) => m.userId === mockAuth.user.id),
  )
  Object.assign(mockFeeds, { tokens: [], shareLinks: [] })
  mockAuth.user = { ...mockAuth.user, createdAt: new Date().toISOString() }
}

/**
 * MSW handlers typed against the generated `paths`: a contract change that the mocks don't follow
 * fails `typecheck`. Shared by the app's mock mode (`pnpm --filter app dev:mock`), Vitest and the
 * Playwright `mocked` project.
 */
export const http = createOpenApiHttp<paths>()

export const handlers = [
  sessionGuard,
  http.get('/health/live', ({ response }) => response(200).json({ status: 'Healthy', checks: {} })),
  http.get('/health/ready', ({ response }) =>
    response(200).json({ status: 'Healthy', checks: { database: 'Healthy' } }),
  ),
  ...authHandlers(http),
  ...accountHandlers(http),
  ...entitlementHandlers(http),

  ...apiTokenHandlers(http),

  ...dataExportHandlers(http),

  ...billingHandlers(http),

  ...historyHandlers(http),

  ...groupHandlers(http),

  ...organizationHandlers(http),

  ...calendarHandlers(http),

  ...eventHandlers(http),

  ...availabilityHandlers(http),

  ...overrideHandlers(http),

  ...bookingHandlers(http),

  ...feedHandlers(http),

  ...appPasswordHandlers(http),
  ...caldavAccountHandlers(http),

  ...importHandlers(http),

  ...adminHandlers(http),

  ...subscriptionHandlers(http),

  ...attendeeHandlers(http),

  ...notificationHandlers(http),
  ...webImportHandlers(http),

  ...reminderHandlers(http),
  ...webhookHandlers(http),
  ...embedHandlers(http),
  ...brandHandlers(http),
]
