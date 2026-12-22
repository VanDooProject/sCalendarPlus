import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import { mockUser } from './auth'

type EntitlementsResponse = components['schemas']['EntitlementsResponse']

/**
 * The mock user's plan: a new account in its reverse trial — Pro limits until `trialEndsAt`
 * (90 days after `mockUser.createdAt`), then Free. Tests override it per case with
 * `server.use(http.get('/api/v1/me/entitlements', …))`.
 */
export const mockEntitlements: EntitlementsResponse = {
  plan: 'pro',
  trialEndsAt: '2026-12-30T08:00:00Z',
  limits: {
    ownedCalendars: 30,
    ownedGroups: 10,
    membersPerGroup: 150,
    eventsWithOverrides: null,
    overridesPerEvent: 25,
    icsSubscriptions: 20,
    minIcsSyncMinutes: 60,
    historyDays: 365,
    editors: 25,
  },
  usage: {
    ownedCalendars: 4,
    ownedGroups: 1,
    eventsWithOverrides: 12,
    eventsWithOverridesByCreator: [
      { userId: mockUser.id, displayName: mockUser.displayName, count: 9 },
      { userId: '01920000-0000-7000-8000-0000000000aa', displayName: 'Tom Trainer', count: 3 },
    ],
    membersPerGroup: [
      { groupId: '0192f2c4-0000-7000-8000-000000000101', name: 'FC Lions', members: 14 },
    ],
    editors: 9,
    readers: 6,
    seats: 9,
  },
}

/** `GET /me/entitlements` (signed out: 401 from the session guard). */
export function entitlementHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  return [
    http.get('/api/v1/me/entitlements', ({ response }) => response(200).json(mockEntitlements)),
    http.put('/api/v1/me/active-calendars', ({ response }) => response(204).empty()),
    http.put('/api/v1/me/active-groups', ({ response }) => response(204).empty()),
  ]
}
