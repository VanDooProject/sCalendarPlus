import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import { mockProblem, mockUser } from './auth'
import { mockCalendars, mockEvent } from './calendars'
import { mockGroup, mockGroups } from './groups'

type Attendee = components['schemas']['AttendeeResponse']

/** Stateful attendees by event id; the mock user is invited to "Training" ({@link mockEvent}). */
export const mockAttendees: Record<string, Attendee[]> = {}

export function resetMockAttendees() {
  for (const id of Object.keys(mockAttendees)) delete mockAttendees[id]
  mockAttendees[mockEvent.id] = [
    {
      userId: mockUser.id,
      displayName: mockUser.displayName,
      optional: false,
      status: 'needs_action',
    },
  ]
}
resetMockAttendees()

const findEvent = (id: string) =>
  mockCalendars.events.find((e) => e.id === id) ??
  mockCalendars.series.find((s) => s.master.id === id)?.master

const respond = (body: unknown, status = 200) =>
  new Response(status === 204 ? null : JSON.stringify(body), {
    status,
    headers: {
      'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json',
    },
  })

const answer = (eventId: string) =>
  respond({
    eventId,
    items: [...(mockAttendees[eventId] ?? [])].sort((a, b) =>
      a.displayName.localeCompare(b.displayName),
    ),
  })

/** Attendees and RSVP (api.md). Inviting someone outside FC Lions to "Training" is external sharing. */
export function attendeeHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  const notFound = (instance: string) => respond(mockProblem('not_found', 404, instance), 404)
  return [
    http.get('/api/v1/events/{id}/attendees', ({ params }) =>
      findEvent(params.id) ? answer(params.id) : notFound(`/api/v1/events/${params.id}/attendees`),
    ),
    http.post('/api/v1/events/{id}/attendees', async ({ params, request }) => {
      const instance = `/api/v1/events/${params.id}/attendees`
      if (!findEvent(params.id)) return notFound(instance)
      const body = await request.json()
      const list = (mockAttendees[params.id] ??= [])
      for (const userId of body.userIds ?? []) {
        const lion = mockGroups.groups
          .find((g) => g.id === mockGroup.id)
          ?.members.some((m) => m.userId === userId)
        if (params.id === mockEvent.id && !lion) {
          const violation = {
            principal: { type: 'user', id: userId },
            level: 'read',
            reason: 'external_sharing',
          }
          return respond(
            {
              ...mockProblem('external_sharing_not_allowed', 403, instance),
              violations: [violation],
            },
            403,
          )
        }
        const member = mockGroups.groups.flatMap((g) => g.members).find((m) => m.userId === userId)
        if (member && !list.some((a) => a.userId === userId)) {
          list.push({
            userId,
            displayName: member.displayName,
            optional: body.optional ?? false,
            status: 'needs_action',
          })
        }
      }
      return answer(params.id)
    }),
    http.delete('/api/v1/events/{id}/attendees/{userId}', ({ params }) => {
      const list = mockAttendees[params.id] ?? []
      const index = list.findIndex((a) => a.userId === params.userId)
      if (index < 0) {
        return notFound(`/api/v1/events/${params.id}/attendees/${params.userId}`)
      }
      list.splice(index, 1)
      return respond(null, 204)
    }),
    http.post('/api/v1/events/{id}/rsvp', async ({ params, request }) => {
      const mine = mockAttendees[params.id]?.find((a) => a.userId === mockUser.id)
      if (!mine) return notFound(`/api/v1/events/${params.id}/rsvp`)
      mine.status = (await request.json()).response
      mine.respondedAt = new Date().toISOString()
      return answer(params.id)
    }),
  ]
}
