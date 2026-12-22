import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import type { ErrorCode, ProblemDetails } from '../index'
import { mockProblem } from './auth'
import { mockCalendar, mockCalendars, mockEvent } from './calendars'
import { mockGroup, mockMembers } from './groups'

type WebImport = components['schemas']['WebImportResponse']
type Approval = components['schemas']['ApprovalResponse']
type ApproverRequest = components['schemas']['ImportApproverRequest']

/** An import of {@link mockCalendar}: the club's web page, approved by the group's admins. */
export const mockWebImport: WebImport = {
  id: '0192f2c4-0000-7000-8000-000000000701',
  calendarId: mockCalendar.id,
  name: 'League fixtures',
  url: 'https://league.example.test/fixtures',
  intervalHours: 168,
  timeZone: 'Europe/Berlin',
  hints: 'Only matches of the first team',
  approval: 'always',
  approvers: [
    {
      principal: { type: 'group', id: mockGroup.id, minRole: 'admin' },
      name: mockGroup.name,
      notify: true,
    },
  ],
  pausedReason: null,
  nextRunAt: '2099-01-01T08:00:00Z',
  lastRun: {
    id: '0192f2c4-0000-7000-8000-000000000711',
    startedAt: '2026-11-01T08:00:00Z',
    finishedAt: '2026-11-01T08:00:09Z',
    status: 'succeeded',
    error: null,
    method: 'llm',
    found: 3,
    pending: 3,
    published: 0,
    skipped: 0,
    incomplete: false,
  },
  pendingCount: 3,
  createdAt: '2026-10-20T08:00:00Z',
  updatedAt: '2026-10-20T08:00:00Z',
  etag: '"import-1"',
}

const time = (dateTime: string, utc: string) => ({ dateTime, timeZone: 'Europe/Berlin', utc })

/** A new match with a likely duplicate, a changed one, and one that is gone from the page. */
export const mockApprovals: readonly Approval[] = [
  {
    id: '0192f2c4-0000-7000-8000-000000000721',
    action: 'create',
    calendar: { id: mockCalendar.id, name: mockCalendar.name },
    source: { id: mockWebImport.id, name: mockWebImport.name },
    sourceUrl: mockWebImport.url,
    proposed: {
      title: 'Lions – Tigers',
      start: time('2026-11-14T15:00:00', '2026-11-14T14:00:00Z'),
      end: time('2026-11-14T17:00:00', '2026-11-14T16:00:00Z'),
      allDay: false,
      location: 'Stadium North',
      description: 'League match, round 12',
      url: 'https://league.example.test/fixtures/12',
      status: 'confirmed',
    },
    edited: false,
    confidence: 0.95,
    duplicateOf: {
      id: mockEvent.id,
      title: 'Lions vs. Tigers',
      start: time('2026-11-14T15:30:00', '2026-11-14T14:30:00Z'),
    },
    createdAt: '2026-11-01T08:00:09Z',
    etag: '"approval-1"',
  },
  {
    id: '0192f2c4-0000-7000-8000-000000000722',
    action: 'update',
    calendar: { id: mockCalendar.id, name: mockCalendar.name },
    source: { id: mockWebImport.id, name: mockWebImport.name },
    sourceUrl: mockWebImport.url,
    proposed: {
      title: 'Bears – Lions',
      start: time('2026-11-21T18:00:00', '2026-11-21T17:00:00Z'),
      end: time('2026-11-21T20:00:00', '2026-11-21T19:00:00Z'),
      allDay: false,
      location: 'Bear Arena',
      description: null,
      url: 'https://league.example.test/fixtures/13',
      status: 'confirmed',
    },
    current: {
      title: 'Bears – Lions',
      start: time('2026-11-21T15:00:00', '2026-11-21T14:00:00Z'),
      end: time('2026-11-21T17:00:00', '2026-11-21T16:00:00Z'),
      allDay: false,
      location: 'Bear Arena',
      description: null,
      url: 'https://league.example.test/fixtures/13',
      status: 'confirmed',
    },
    changedFields: ['times'],
    edited: false,
    confidence: 0.6,
    eventId: '0192f2c4-0000-7000-8000-000000000731',
    createdAt: '2026-11-01T08:00:09Z',
    etag: '"approval-2"',
  },
  {
    id: '0192f2c4-0000-7000-8000-000000000723',
    action: 'cancel',
    calendar: { id: mockCalendar.id, name: mockCalendar.name },
    source: { id: mockWebImport.id, name: mockWebImport.name },
    sourceUrl: mockWebImport.url,
    proposed: {
      title: 'Friendly tournament',
      start: { date: '2026-11-28' },
      end: { date: '2026-11-30' },
      allDay: true,
      location: null,
      description: null,
      url: null,
      status: 'cancelled',
    },
    current: {
      title: 'Friendly tournament',
      start: { date: '2026-11-28' },
      end: { date: '2026-11-30' },
      allDay: true,
      location: null,
      description: null,
      url: null,
      status: 'confirmed',
    },
    edited: false,
    confidence: 1,
    eventId: '0192f2c4-0000-7000-8000-000000000732',
    createdAt: '2026-11-01T08:00:09Z',
    etag: '"approval-3"',
  },
]

export interface MockWebImportsState {
  imports: WebImport[]
  approvals: Approval[]
  version: number
}

const seed = (): MockWebImportsState => ({
  imports: [structuredClone(mockWebImport)],
  approvals: structuredClone([...mockApprovals]),
  version: 1,
})

export const mockWebImports: MockWebImportsState = seed()

export function resetMockWebImports(): void {
  Object.assign(mockWebImports, seed())
}

export function webImportHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  const problem = (
    code: ErrorCode,
    status: number,
    instance: string,
    extras: Partial<ProblemDetails> = {},
  ): Response =>
    new Response(JSON.stringify(mockProblem(code, status, instance, extras)), {
      status,
      headers: { 'Content-Type': 'application/problem+json' },
    })
  const checkIfMatch = (request: Request, etag: string, instance: string) => {
    const ifMatch = request.headers.get('If-Match')
    if (!ifMatch) return problem('precondition_required', 428, instance)
    if (ifMatch !== '*' && ifMatch !== etag) return problem('precondition_failed', 412, instance)
    return null
  }
  const nextEtag = (name: string) => `"${name}-${++mockWebImports.version + 100}"`
  const pendingOf = (id: string) => mockWebImports.approvals.filter((a) => a.source.id === id)
  const withCount = (i: WebImport): WebImport => ({ ...i, pendingCount: pendingOf(i.id).length })
  const nameOf = (type: string, id: string) =>
    type === 'group'
      ? mockGroup.name
      : (mockMembers.find((m) => m.userId === id)?.displayName ?? 'Eve')
  const approvers = (requests: readonly ApproverRequest[]): WebImport['approvers'] =>
    requests.map(({ principal, notify }) => ({
      principal: {
        type: principal.type,
        id: principal.id,
        minRole: principal.type === 'group' ? (principal.minRole ?? 'viewer') : null,
      },
      name: nameOf(principal.type, principal.id),
      notify: notify ?? true,
    }))

  return [
    http.get('/api/v1/calendars/{id}/web-imports', ({ params, response }) =>
      response(200).json({
        items: mockWebImports.imports.filter((i) => i.calendarId === params.id).map(withCount),
      }),
    ),

    http.post('/api/v1/calendars/{id}/web-imports', async ({ params, request, response }) => {
      const instance = `/api/v1/calendars/${params.id}/web-imports`
      const body = await request.json()
      if (!mockCalendars.calendars.some((c) => c.id === params.id))
        return response.untyped(problem('not_found', 404, instance))
      if (!body.url.startsWith('https://') || !body.termsAccepted) {
        return response.untyped(
          problem('validation_failed', 400, instance, {
            errors: { url: ['Use the public address of a web page.'] },
          }),
        )
      }
      const now = new Date().toISOString()
      const created: WebImport = {
        ...mockWebImport,
        id: crypto.randomUUID(),
        calendarId: params.id,
        name: body.name || new URL(body.url).host,
        url: body.url,
        intervalHours: body.intervalHours ?? 168,
        timeZone: body.timeZone ?? 'Europe/Berlin',
        hints: body.hints || null,
        approval: body.approval ?? 'always',
        approvers: approvers(body.approvers ?? []),
        nextRunAt: now,
        lastRun: null,
        createdAt: now,
        updatedAt: now,
        etag: nextEtag('import'),
      }
      mockWebImports.imports.push(created)
      return response(201).json(withCount(created), { headers: { ETag: created.etag } })
    }),

    http.patch('/api/v1/web-imports/{id}', async ({ params, request, response }) => {
      const instance = `/api/v1/web-imports/${params.id}`
      const current = mockWebImports.imports.find((i) => i.id === params.id)
      if (!current) return response.untyped(problem('not_found', 404, instance))
      const refused = checkIfMatch(request, current.etag, instance)
      if (refused) return response.untyped(refused)
      const body = await request.json()
      Object.assign(current, {
        name: body.name ?? current.name,
        url: body.url ?? current.url,
        intervalHours: body.intervalHours ?? current.intervalHours,
        timeZone: body.timeZone ?? current.timeZone,
        hints: body.hints === '' ? null : (body.hints ?? current.hints),
        approval: body.approval ?? current.approval,
        approvers: body.approvers ? approvers(body.approvers) : current.approvers,
        pausedReason: body.paused == null ? current.pausedReason : body.paused ? 'user' : null,
        nextRunAt: body.paused ? null : (current.nextRunAt ?? new Date().toISOString()),
        etag: nextEtag('import'),
      })
      return response(200).json(withCount(current), { headers: { ETag: current.etag } })
    }),

    http.delete('/api/v1/web-imports/{id}', ({ params, request, response }) => {
      const instance = `/api/v1/web-imports/${params.id}`
      const current = mockWebImports.imports.find((i) => i.id === params.id)
      if (!current) return response.untyped(problem('not_found', 404, instance))
      const refused = checkIfMatch(request, current.etag, instance)
      if (refused) return response.untyped(refused)
      mockWebImports.imports = mockWebImports.imports.filter((i) => i !== current)
      mockWebImports.approvals = mockWebImports.approvals.filter((a) => a.source.id !== current.id)
      return response(204).empty()
    }),

    http.post('/api/v1/web-imports/{id}/run', ({ response }) => response(202).empty()),

    http.get('/api/v1/web-imports/{id}/runs', ({ params, response }) => {
      const run = mockWebImports.imports.find((i) => i.id === params.id)?.lastRun
      return response(200).json({ items: run ? [run] : [] })
    }),

    http.get('/api/v1/approvals', ({ query, response }) => {
      const sourceId = query.get('sourceId')
      const items = sourceId ? pendingOf(sourceId) : mockWebImports.approvals
      return response(200).json({ items, nextCursor: null })
    }),

    http.get('/api/v1/approvals/count', ({ response }) =>
      response(200).json({ count: mockWebImports.approvals.length }),
    ),

    http.patch('/api/v1/approvals/{id}', async ({ params, request, response }) => {
      const instance = `/api/v1/approvals/${params.id}`
      const current = mockWebImports.approvals.find((a) => a.id === params.id)
      if (!current) return response.untyped(problem('not_found', 404, instance))
      const refused = checkIfMatch(request, current.etag, instance)
      if (refused) return response.untyped(refused)
      const body = await request.json()
      const p = current.proposed
      current.proposed = {
        ...p,
        title: body.title ?? p.title,
        location: body.location === '' ? null : (body.location ?? p.location),
        description: body.description === '' ? null : (body.description ?? p.description),
        allDay: body.start ? !!body.start.date : p.allDay,
        start: body.start ? (body.start as typeof p.start) : p.start,
        end: body.end ? (body.end as typeof p.end) : p.end,
      }
      current.edited = true
      current.etag = nextEtag('approval')
      return response(200).json(current, { headers: { ETag: current.etag } })
    }),

    http.post('/api/v1/approvals/decisions', async ({ request, response }) => {
      const { ids } = await request.json()
      const results = ids.map((id) => ({
        id,
        error: mockWebImports.approvals.some((a) => a.id === id) ? null : 'not_found',
      }))
      mockWebImports.approvals = mockWebImports.approvals.filter((a) => !ids.includes(a.id))
      return response(200).json({ results })
    }),
  ]
}
