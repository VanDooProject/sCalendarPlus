import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import type { ErrorCode } from '../index'
import { mockAuth, mockProblem } from './auth'
import { mockCalendar, mockCalendars } from './calendars'
import { mockIcsReport } from './imports'

type IcsSubscription = components['schemas']['IcsSubscriptionResponse']

/** A subscription of {@link mockCalendar} whose last update failed. */
export const mockSubscription: IcsSubscription = {
  id: '0192f2c4-0000-7000-8000-000000000721',
  calendarId: mockCalendar.id,
  name: 'League schedule',
  host: 'league.example.org',
  intervalMinutes: 60,
  enabled: true,
  lastRunAt: '2026-10-16T08:00:00Z',
  lastSuccessAt: '2026-10-15T08:00:00Z',
  lastError: 'timeout',
  nextRunAt: '2026-10-16T10:00:00Z',
  eventCount: 12,
  createdBy: '0192f2c4-0000-7000-8000-000000000001',
  createdAt: '2026-10-01T08:00:00Z',
}

/** The external calendar behind every address of the mock. */
const externalCalendar = [
  'BEGIN:VCALENDAR',
  ...['Home game', 'Away game', 'Board'].flatMap((title, i) => [
    'BEGIN:VEVENT',
    `UID:external-${i}@example.org`,
    `SUMMARY:${title}`,
    `DTSTART;VALUE=DATE:2026112${i}`,
    ...(title === 'Board' ? ['CLASS:PRIVATE'] : []),
    'END:VEVENT',
  ]),
  'END:VCALENDAR',
].join('\r\n')

export const mockSubscriptions: { items: IcsSubscription[]; urls: string[]; sequence: number } = {
  items: [{ ...mockSubscription }],
  urls: [],
  sequence: 0,
}

export function resetMockSubscriptions(): void {
  Object.assign(mockSubscriptions, { items: [{ ...mockSubscription }], urls: [], sequence: 0 })
}

/**
 * `/api/v1/calendars/{id}/ics-subscriptions` and `/api/v1/ics-subscriptions/{id}` like the api, for calendar
 * managers. Addresses containing `missing` answer `ics_fetch_failed`, `page` is not a calendar. Updates "run"
 * right after the request that starts them.
 */
export function subscriptionHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  const problem = (code: ErrorCode, status: number, instance: string, extras = {}) =>
    new Response(JSON.stringify(mockProblem(code, status, instance, extras)), {
      status,
      headers: { 'Content-Type': 'application/problem+json' },
    })
  const refuse = (calendarId: string, instance: string) => {
    const calendar = mockCalendars.calendars.find((c) => c.id === calendarId)
    if (!calendar) return problem('not_found', 404, instance)
    return ['manage', 'owner'].includes(calendar.myLevel)
      ? undefined
      : problem('insufficient_permission', 403, instance)
  }
  const refuseUrl = (url: string, instance: string) => {
    if (!/^(https?|webcals?):\/\/[^/@]+/i.test(url))
      return problem('validation_failed', 400, instance)
    if (url.includes('missing'))
      return problem('ics_fetch_failed', 422, instance, { reason: 'not_found' })
    return url.includes('page') ? problem('ics_invalid', 422, instance) : undefined
  }
  const find = (id: string) => mockSubscriptions.items.find((s) => s.id === id)
  const update = (subscription: IcsSubscription) => {
    subscription.lastRunAt = subscription.lastSuccessAt = new Date().toISOString()
    subscription.lastError = null
    subscription.eventCount ||= 3
  }

  return [
    http.get('/api/v1/calendars/{id}/ics-subscriptions', ({ params, response }) => {
      const refused = refuse(params.id, `/api/v1/calendars/${params.id}/ics-subscriptions`)
      return (
        refused ??
        response(200).json({
          items: mockSubscriptions.items.filter((s) => s.calendarId === params.id),
          minIntervalMinutes: 15,
        })
      )
    }),

    http.post(
      '/api/v1/calendars/{id}/ics-subscriptions/preview',
      async ({ params, request, response }) => {
        const instance = `/api/v1/calendars/${params.id}/ics-subscriptions/preview`
        const { url } = await request.json()
        return (
          refuse(params.id, instance) ??
          refuseUrl(url, instance) ??
          response(200).json(mockIcsReport(params.id, externalCalendar, true))
        )
      },
    ),

    http.post('/api/v1/calendars/{id}/ics-subscriptions', async ({ params, request, response }) => {
      const instance = `/api/v1/calendars/${params.id}/ics-subscriptions`
      const body = await request.json()
      const refused = refuse(params.id, instance) ?? refuseUrl(body.url, instance)
      if (refused) return refused
      if (mockCalendars.calendars.find((c) => c.id === params.id)?.frozen)
        return problem('calendar_frozen', 409, instance)
      if (mockSubscriptions.urls.includes(body.url)) return problem('conflict', 409, instance)
      mockSubscriptions.urls.push(body.url)
      mockSubscriptions.sequence += 1
      const host = new URL(body.url.replace(/^webcals?:/i, 'https:')).host
      const created: IcsSubscription = {
        ...mockSubscription,
        id: `0192f2c4-0000-7000-8000-${String(730 + mockSubscriptions.sequence).padStart(12, '0')}`,
        calendarId: params.id,
        name: body.name || host,
        host,
        intervalMinutes: body.intervalMinutes ?? 60,
        lastRunAt: null,
        lastSuccessAt: null,
        lastError: null,
        eventCount: 0,
        createdBy: mockAuth.user.id,
        createdAt: new Date().toISOString(),
      }
      mockSubscriptions.items.push({ ...created })
      update(mockSubscriptions.items.at(-1)!)
      return response(201).json(created)
    }),

    http.patch('/api/v1/ics-subscriptions/{id}', async ({ params, request, response }) => {
      const subscription = find(params.id)
      if (!subscription) return problem('not_found', 404, `/api/v1/ics-subscriptions/${params.id}`)
      const body = await request.json()
      if (body.name) subscription.name = body.name
      if (body.intervalMinutes) subscription.intervalMinutes = body.intervalMinutes
      if (body.enabled && !subscription.enabled) update(subscription)
      subscription.enabled = body.enabled ?? subscription.enabled
      return response(200).json(subscription)
    }),

    http.post('/api/v1/ics-subscriptions/{id}/sync', ({ params }) => {
      const instance = `/api/v1/ics-subscriptions/${params.id}/sync`
      const subscription = find(params.id)
      if (!subscription) return problem('not_found', 404, instance)
      if (!subscription.enabled) return problem('conflict', 409, instance)
      update(subscription)
      return new Response(null, { status: 202 })
    }),

    http.delete('/api/v1/ics-subscriptions/{id}', ({ params, response }) => {
      if (!find(params.id))
        return problem('not_found', 404, `/api/v1/ics-subscriptions/${params.id}`)
      mockSubscriptions.items = mockSubscriptions.items.filter((s) => s.id !== params.id)
      return response(204).empty()
    }),
  ]
}
