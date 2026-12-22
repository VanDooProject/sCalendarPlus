import type { createOpenApiHttp } from 'openapi-msw'
import type { paths } from '../schema'
import { mockProblem } from './auth'
import { mockCalendars } from './calendars'

/** Stateful reminders of the mock user: minutes before the start by event id. */
export const mockReminders: Record<string, number[]> = {}

export function resetMockReminders(): void {
  for (const id of Object.keys(mockReminders)) delete mockReminders[id]
}

const exists = (id: string) =>
  mockCalendars.events.some((e) => e.id === id) ||
  mockCalendars.series.some((s) => s.master.id === id)

/** `/events/{id}/reminders` (api.md): the caller's own reminders. */
export function reminderHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  return [
    http.get('/api/v1/events/{id}/reminders', ({ params, response }) =>
      exists(params.id)
        ? response(200).json({
            eventId: params.id,
            minutesBefore: mockReminders[params.id] ?? [],
          })
        : response('default').json(
            mockProblem('not_found', 404, `/api/v1/events/${params.id}/reminders`),
            { status: 404 },
          ),
    ),
    http.put('/api/v1/events/{id}/reminders', async ({ params, request, response }) => {
      if (!exists(params.id)) {
        return response('default').json(
          mockProblem('not_found', 404, `/api/v1/events/${params.id}/reminders`),
          { status: 404 },
        )
      }
      const { minutesBefore } = await request.json()
      const minutes = [...new Set(minutesBefore)].sort((a, b) => a - b)
      mockReminders[params.id] = minutes
      return response(200).json({ eventId: params.id, minutesBefore: minutes })
    }),
  ]
}
