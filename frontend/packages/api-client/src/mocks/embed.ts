import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import { mockProblem } from './auth'
import { mockCalendar } from './calendars'
import { mockFeeds } from './feeds'

type EmbeddedEvent = components['schemas']['EmbeddedEventResponse']
type Report = components['schemas']['ReportCalendarRequest']

/** Website links of {@link mockCalendar} that always work: with details (Free plan) and busy times only. */
export const mockEmbedTokens = {
  read: 'mockEmbedRead'.padEnd(43, 'x'),
  busy: 'mockEmbedBusy'.padEnd(43, 'x'),
}

/** Abuse reports sent (reset per test with {@link resetMockEmbed}). */
export const mockReports: Report[] = []

export function resetMockEmbed(): void {
  mockReports.length = 0
}

function levelOf(token: string | null): string | null {
  if (token === mockEmbedTokens.read) return 'read'
  if (token === mockEmbedTokens.busy) return 'free_busy'
  const id = mockFeeds.embedTokens[token ?? '']
  return mockFeeds.shareLinks.find((l) => l.id === id)?.level ?? null
}

/** Events in the middle of any window: a training, an all-day open day, a busy one and a cancelled one. */
function eventsIn(from: string, busyOnly: boolean): EmbeddedEvent[] {
  const day = (offset: number) =>
    new Date(Date.parse(from) + offset * 86_400_000 + 43_200_000).toISOString().slice(0, 10)
  const timed = (offset: number, start: string, end: string) => {
    const at = (time: string) => ({
      dateTime: `${day(offset)}T${time}:00`,
      timeZone: 'Europe/Berlin',
      utc: new Date(`${day(offset)}T${time}:00+01:00`).toISOString(),
    })
    return { start: at(start), end: at(end), allDay: false }
  }
  const none = { description: null, location: null, url: null, color: null }
  const busy = { ...none, title: null, status: null }
  const items: EmbeddedEvent[] = [
    {
      ...none,
      id: 'training',
      title: 'Training',
      description: 'Bring your shoes.',
      location: 'Sports hall',
      url: 'https://club.example/training',
      status: 'confirmed',
      ...timed(10, '18:00', '20:00'),
    },
    { ...busy, id: 'board', ...timed(12, '19:00', '21:00') },
    {
      ...none,
      id: 'open-day',
      title: 'Open day',
      status: 'confirmed',
      start: { date: day(16) },
      end: { date: day(17) },
      allDay: true,
    },
    {
      ...none,
      id: 'match',
      title: 'Friendly match',
      status: 'cancelled',
      ...timed(17, '15:00', '17:00'),
    },
  ]
  return busyOnly ? items.map((e) => ({ ...e, ...busy })) : items
}

/** The public endpoints of the calendar widget (`/api/v1/embed/calendar`), like the api. */
export function embedHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  const notFound = (instance: string) => mockProblem('not_found', 404, instance)

  return [
    http.get('/api/v1/embed/calendar', ({ request, response }) => {
      const level = levelOf(request.headers.get('X-Share-Token'))
      if (!level) {
        return response('default').json(notFound('/api/v1/embed/calendar'), { status: 404 })
      }
      return response(200).json({
        name: mockCalendar.name,
        color: mockCalendar.color,
        timeZone: 'Europe/Berlin',
        level,
        poweredBy: true,
      })
    }),

    http.get('/api/v1/embed/calendar/events', ({ request, query, response }) => {
      const level = levelOf(request.headers.get('X-Share-Token'))
      if (!level) {
        return response('default').json(notFound('/api/v1/embed/calendar/events'), { status: 404 })
      }
      return response(200).json({
        items: eventsIn(query.get('from') ?? '', level === 'free_busy'),
        truncated: false,
      })
    }),

    http.post('/api/v1/embed/calendar/report', async ({ request, response }) => {
      if (!levelOf(request.headers.get('X-Share-Token'))) {
        return response('default').json(notFound('/api/v1/embed/calendar/report'), { status: 404 })
      }
      mockReports.push(await request.json())
      return response(204).empty()
    }),
  ]
}
