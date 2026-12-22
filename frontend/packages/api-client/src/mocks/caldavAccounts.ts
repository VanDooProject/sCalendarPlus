import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import { mockProblem } from './auth'
import { mockCalendars, mockPersonalCalendar } from './calendars'

type Account = components['schemas']['CalDavConnectionResponse']
type Link = components['schemas']['CalDavLinkResponse']
type RemoteCalendar = components['schemas']['RemoteCalendarResponse']
type ErrorCode = components['schemas']['ErrorCode']

/** The mock user's synced calendar at Zoho. */
export const mockCalDavLink: Link = {
  id: '0192f2c4-0000-7000-8000-000000000a02',
  url: 'https://calendar.zoho.eu/caldav/1/events/',
  name: 'Work',
  mode: 'two_way',
  calendarId: mockPersonalCalendar.id,
  sendRestricted: false,
  lastRunAt: '2026-10-16T07:45:00Z',
  lastSuccessAt: '2026-10-16T07:45:00Z',
  lastError: null,
  pendingDeletions: 0,
  eventCount: 12,
  skippedCount: 0,
  bookingPageCount: 0,
}

export const mockCalDavAccount: Account = {
  id: '0192f2c4-0000-7000-8000-000000000a01',
  name: 'Zoho Calendar',
  serverUrl: 'https://calendar.zoho.eu/',
  username: 'mia@example.com',
  needsReconnect: false,
  links: [mockCalDavLink],
  createdAt: '2026-10-01T08:00:00Z',
}

/** What every mock account offers. */
export const mockRemoteCalendars: RemoteCalendar[] = [
  { url: mockCalDavLink.url, name: 'Work', readOnly: false },
  { url: 'https://calendar.zoho.eu/caldav/2/events/', name: 'Travel', readOnly: false },
  { url: 'https://calendar.zoho.eu/caldav/3/events/', name: 'Holidays', readOnly: true },
]

const seed = () => ({ items: [structuredClone(mockCalDavAccount)], sequence: 0 })

/** Mutable connected accounts of the mocks (reset per test with {@link resetMockCalDavAccounts}). */
export const mockCalDavAccounts: { items: Account[]; sequence: number } = seed()

export function resetMockCalDavAccounts(): void {
  Object.assign(mockCalDavAccounts, seed())
}

/** `/caldav-connections` and `/caldav-links` like the api; the password `wrong` is refused. */
export function caldavAccountHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  const problem = (code: ErrorCode, status: number, instance: string, extras = {}) =>
    new Response(JSON.stringify(mockProblem(code, status, instance, extras)), {
      status,
      headers: { 'Content-Type': 'application/problem+json' },
    })
  const account = (id: string) => mockCalDavAccounts.items.find((a) => a.id === id)
  const link = (id: string) =>
    mockCalDavAccounts.items.flatMap((a) => a.links).find((l) => l.id === id)
  const nextId = () => {
    mockCalDavAccounts.sequence += 1
    return `0192f2c4-0000-7000-8000-${String(990 + mockCalDavAccounts.sequence).padStart(12, '0')}`
  }
  const refused = (instance: string) =>
    problem('caldav_failed', 422, instance, { reason: 'access_denied' })
  const connections = '/api/v1/caldav-connections'

  return [
    http.get('/api/v1/caldav-connections', ({ response }) =>
      response(200).json({ items: mockCalDavAccounts.items }),
    ),

    http.post('/api/v1/caldav-connections', async ({ request, response }) => {
      const body = await request.json()
      if (body.password === 'wrong') return refused(connections)
      const created: Account = {
        id: nextId(),
        name: body.name ?? new URL(body.serverUrl).host,
        serverUrl: body.serverUrl,
        username: body.username,
        needsReconnect: false,
        links: [],
        createdAt: new Date().toISOString(),
      }
      mockCalDavAccounts.items = [...mockCalDavAccounts.items, created]
      return response(201).json(created)
    }),

    http.patch('/api/v1/caldav-connections/{id}', async ({ params, request, response }) => {
      const instance = `${connections}/${params.id}`
      const found = account(params.id)
      if (!found) return problem('not_found', 404, instance)
      const body = await request.json()
      if (body.password === 'wrong') return refused(instance)
      if (body.password) found.needsReconnect = false
      if (body.name) found.name = body.name
      return response(200).json(found)
    }),

    http.delete('/api/v1/caldav-connections/{id}', ({ params, response }) => {
      if (!account(params.id)) return problem('not_found', 404, `${connections}/${params.id}`)
      mockCalDavAccounts.items = mockCalDavAccounts.items.filter((a) => a.id !== params.id)
      return response(204).empty()
    }),

    http.get('/api/v1/caldav-connections/{id}/calendars', ({ params, response }) =>
      account(params.id)
        ? response(200).json({ items: mockRemoteCalendars })
        : problem('not_found', 404, `${connections}/${params.id}/calendars`),
    ),

    http.post('/api/v1/caldav-connections/{id}/links', async ({ params, request, response }) => {
      const instance = `${connections}/${params.id}/links`
      const found = account(params.id)
      const body = await request.json()
      const remote = mockRemoteCalendars.find((c) => c.url === body.url)
      const live = body.mode === 'live_only'
      if (!found || (!live && !mockCalendars.calendars.some((c) => c.id === body.calendarId)))
        return problem('not_found', 404, instance)
      if (!remote || (live && (body.calendarId || remote.readOnly)))
        return problem('validation_failed', 400, instance)
      const now = new Date().toISOString()
      const created: Link = {
        ...mockCalDavLink,
        id: nextId(),
        url: remote.url,
        name: remote.name,
        mode: body.mode,
        calendarId: body.calendarId ?? null,
        sendRestricted: body.sendRestricted ?? false,
        lastRunAt: live ? null : now,
        lastSuccessAt: live ? null : now,
        eventCount: 0,
      }
      found.links = [...found.links, created]
      return response(201).json(created)
    }),

    http.patch('/api/v1/caldav-links/{id}', async ({ params, request, response }) => {
      const found = link(params.id)
      if (!found) return problem('not_found', 404, `/api/v1/caldav-links/${params.id}`)
      const body = await request.json()
      if (body.mode) found.mode = body.mode
      found.sendRestricted = body.sendRestricted ?? found.sendRestricted
      return response(200).json(found)
    }),

    http.post('/api/v1/caldav-links/{id}/sync', ({ params, query, response }) => {
      const found = link(params.id)
      if (!found) return problem('not_found', 404, `/api/v1/caldav-links/${params.id}/sync`)
      found.lastRunAt = found.lastSuccessAt = new Date().toISOString()
      if (query.get('confirmDeletions') === 'true') {
        found.pendingDeletions = 0
        found.lastError = null
      }
      return response(202).empty()
    }),

    http.delete('/api/v1/caldav-links/{id}', ({ params, response }) => {
      if (!link(params.id)) return problem('not_found', 404, `/api/v1/caldav-links/${params.id}`)
      for (const a of mockCalDavAccounts.items) a.links = a.links.filter((l) => l.id !== params.id)
      return response(204).empty()
    }),
  ]
}
