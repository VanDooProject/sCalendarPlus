import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import { mockCalendars, mockOccurrences } from './calendars'

type Item = components['schemas']['PrincipalAvailabilityResponse']

/** Busy times of the calendars each principal owns (all-day events are placed in UTC here). */
export function availabilityHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  return [
    http.post('/api/v1/availability', async ({ request, response }) => {
      const body = await request.json()
      const from = Date.parse(body.from ?? '')
      const to = Date.parse(body.to ?? '')
      const events = [
        ...mockCalendars.events,
        ...mockCalendars.series.flatMap((s) => mockOccurrences(s)),
      ]
      const items = (body.principals ?? []).map((principal): Item => {
        const owned = mockCalendars.calendars
          .filter((c) => c.owner.type === principal.type && c.owner.id === principal.id)
          .map((c) => c.id)
        const busy: { start: number; end: number }[] = []
        events
          .filter((e) => owned.includes(e.calendarId) && e.transparency !== 'transparent')
          .map((e) => ({
            start: Math.max(Date.parse(e.start.utc ?? `${e.start.date}T00:00:00Z`), from),
            end: Math.min(Date.parse(e.end.utc ?? `${e.end.date}T00:00:00Z`), to),
          }))
          .filter((b) => b.start < b.end)
          .sort((a, b) => a.start - b.start)
          .forEach((b) => {
            const last = busy.at(-1)
            if (last && b.start <= last.end) last.end = Math.max(last.end, b.end)
            else busy.push(b)
          })
        return {
          principal,
          known: owned.length > 0,
          busy: busy.map((b) => ({
            start: new Date(b.start).toISOString(),
            end: new Date(b.end).toISOString(),
          })),
        }
      })
      return response(200).json({ items, truncated: false })
    }),
  ]
}
