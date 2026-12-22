import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import { mockUser } from './auth'

type HistoryResponse = components['schemas']['HistoryResponse']
type Entry = HistoryResponse['items'][number]

const adam = '0192f2c4-0000-7000-8000-000000000002'
const eve = '0192f2c4-0000-7000-8000-000000000005'
const lions = '0192f2c4-0000-7000-8000-000000000101'
const club = '0192f2c4-0000-7000-8000-000000000301'
const training = '0192f2c4-0000-7000-8000-000000000401'

const mia = { kind: 'user', userId: mockUser.id, name: mockUser.displayName }
const entry = (n: number, at: string, rest: Omit<Entry, 'id' | 'at'>): Entry => ({
  id: `0192f2c4-0000-7000-8000-0000000009${String(n).padStart(2, '0')}`,
  at,
  ...rest,
})
const trainingEntry = { resourceType: 'event', resourceId: training, title: 'Training' }

const events: Entry[] = [
  entry(1, '2026-11-01T19:12:00Z', {
    ...trainingEntry,
    action: 'event.overrides.changed',
    actor: mia,
    changes: [
      { field: 'overrides', before: null, after: `user:${eve} → read\neveryone → free_busy` },
    ],
  }),
  entry(2, '2026-10-30T08:05:00Z', {
    ...trainingEntry,
    action: 'event.updated',
    actor: { kind: 'user', userId: adam, name: 'Adam' },
    changes: [
      { field: 'location', before: 'Pitch 1', after: 'Pitch 2' },
      { field: 'times.start', before: '2026-11-02T17:30:00', after: '2026-11-02T18:00:00' },
    ],
  }),
  entry(3, '2026-10-12T10:00:00Z', {
    ...trainingEntry,
    action: 'event.created',
    actor: mia,
    changes: [],
  }),
]

const calendarEntries: Entry[] = [
  entry(4, '2026-10-05T07:30:00Z', {
    action: 'calendar.grant.created',
    actor: mia,
    resourceType: 'calendar',
    resourceId: club,
    title: null,
    changes: [
      { field: 'principal', before: null, after: `user:${eve}` },
      { field: 'level', before: null, after: 'edit' },
    ],
  }),
  entry(5, '2026-10-01T08:00:00Z', {
    action: 'calendar.created',
    actor: mia,
    resourceType: 'calendar',
    resourceId: club,
    title: 'FC Lions – Club',
    changes: [],
  }),
]

const groupEntries: Entry[] = [
  entry(6, '2026-10-20T18:00:00Z', {
    action: 'group.member.role_changed',
    actor: mia,
    resourceType: 'group',
    resourceId: lions,
    title: null,
    changes: [
      { field: 'userId', before: adam, after: adam },
      { field: 'role', before: 'member', after: 'admin' },
    ],
  }),
  entry(7, '2026-10-01T07:55:00Z', {
    action: 'group.created',
    actor: mia,
    resourceType: 'group',
    resourceId: lions,
    title: 'FC Lions',
    changes: [],
  }),
]

/** The same few entries for every event, calendar and group. Tests override it with `server.use`. */
export const mockHistory: Record<'event' | 'calendar' | 'group', HistoryResponse> = (() => {
  const page = (items: Entry[]): HistoryResponse => ({
    items,
    nextCursor: null,
    names: { [adam]: 'Adam', [eve]: 'Eve' },
    plan: 'pro',
    historyDays: 365,
    canUpgrade: true,
  })
  return {
    event: page(events),
    calendar: page([...events, ...calendarEntries]),
    group: page(groupEntries),
  }
})()

export function historyHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  return [
    http.get('/api/v1/audit', ({ query, response }) =>
      response(200).json(
        mockHistory[query.get('resourceType') as keyof typeof mockHistory] ?? mockHistory.calendar,
      ),
    ),
  ]
}
