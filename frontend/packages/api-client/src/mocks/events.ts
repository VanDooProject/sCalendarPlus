import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import type { ErrorCode } from '../index'
import { mockProblem } from './auth'
import {
  mockCalendar,
  mockCalendars,
  mockEvent,
  mockOccurrences,
  mockResolveWallTime,
  mockSeriesDates,
  mockSeriesEtag,
  type SeriesRecord,
} from './calendars'
import { mockRuleDates, mockRuleWithEnd } from './recurrence'

type CalendarEvent = components['schemas']['EventResponse']
type EventTime = components['schemas']['EventTimeResponse']
type EventTimeRequest = components['schemas']['EventTimeRequest']
type Warning = components['schemas']['EventWarningResponse']

/**
 * Saving an event with this title simulates a concurrent change first (once per event): the
 * `PATCH` answers `412` and the event's location changes, so the conflict flow can be tested.
 */
export const mockConflictTitle = 'Edited elsewhere'

const rank = ['none', 'free_busy', 'read', 'contribute', 'edit', 'manage', 'owner']
const atLeast = (level: string, minimum: string) => rank.indexOf(level) >= rank.indexOf(minimum)

let counter = 1
const nextEtag = (id: string) => `"${id.slice(-4)}-${++counter}"`
const conflicted = new Set<string>()

function problem(code: ErrorCode, status: number, instance: string): Response {
  return new Response(JSON.stringify(mockProblem(code, status, instance)), {
    status,
    headers: { 'Content-Type': 'application/problem+json' },
  })
}

function checkIfMatch(request: Request, etag: string, instance: string): Response | null {
  const ifMatch = request.headers.get('If-Match')
  if (!ifMatch) return problem('precondition_required', 428, instance)
  if (ifMatch !== '*' && ifMatch !== etag) return problem('precondition_failed', 412, instance)
  return null
}

/** A time value of a request as the api resolves it (DST gaps shift forward with a warning). */
function resolveTime(
  value: EventTimeRequest | null | undefined,
  zone: string,
  field: string,
  warnings: Warning[],
): EventTime {
  if (value?.date) return { date: value.date }
  const timeZone = value?.timeZone ?? zone
  const requested = (value?.dateTime ?? '').slice(0, 19)
  const resolved = mockResolveWallTime(requested, timeZone)
  if (resolved.shifted) {
    warnings.push({
      code: 'time_shifted_dst_gap',
      field,
      message: `${requested} does not exist in ${timeZone}; shifted to ${resolved.dateTime}.`,
      requested,
      resolved: resolved.dateTime,
      utc: resolved.utc,
    })
  }
  return { dateTime: resolved.dateTime, timeZone, utc: resolved.utc }
}

const json = (body: unknown, status = 200, etag?: string) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json', ...(etag ? { ETag: etag } : {}) },
  })

/** Merge-patch semantics of the text members: empty string removes, null/absent keeps. */
const text = (value: string | null | undefined, current: string | null | undefined) =>
  value === '' ? null : (value ?? current ?? null)

/** Lower case without accents, as the search compares. */
const fold = (value: string) =>
  value.normalize('NFD').replace(/\p{M}/gu, '').replace(/ß/g, 'ss').toLowerCase()

const filterOf = () => ({
  categories: mockCalendars.filter.categories,
  etag: `"filter-${mockCalendars.filter.version}"`,
})

/**
 * The `coverTitle` member after a merge patch, like the api: absent keeps it, `null` or empty
 * removes it (the member is then left out of the representation).
 */
function coverTitle(
  patch: { coverTitle?: string | null },
  current: string | null | undefined,
): { coverTitle?: string } {
  const value = 'coverTitle' in patch ? patch.coverTitle?.trim() : (current ?? undefined)
  return { coverTitle: value || undefined }
}

/**
 * The `coverTitle` of an occurrence's exception after a patch, like the api: `""` means "no cover
 * title for this occurrence" (null or empty in the patch), `undefined` inherits the series' (a
 * value equal to the series' one).
 */
function occurrenceCoverTitle(
  value: string | null | undefined,
  series: string | null | undefined,
): string | undefined {
  const trimmed = value?.trim() ?? ''
  return trimmed === (series ?? '') ? undefined : trimmed
}

function findSeries(id: string): SeriesRecord | undefined {
  return mockCalendars.series.find((s) => s.master.id === id)
}

type Recurrence = components['schemas']['EventRecurrenceRequest']

/** The stored recurrence of a request: `UNTIL` dates of timed series mean the end of that day (UTC). */
function storeRecurrence(value: Recurrence, start: EventTime): CalendarEvent['recurrence'] {
  const rrule = (value.rrule ?? '').replace(/UNTIL=(\d{4})(\d{2})(\d{2})(?=;|$)/, (all, y, m, d) =>
    start.date
      ? all
      : `UNTIL=${mockResolveWallTime(`${y}-${m}-${d}T23:59:59`, start.timeZone ?? 'UTC').utc.replace(/[-:]/g, '')}`,
  )
  return {
    rrule,
    ...(value.rdates?.length ? { rdates: value.rdates } : {}),
    ...(value.exdates?.length ? { exdates: value.exdates } : {}),
  }
}

const wallClock = (time: EventTime) => Date.parse(time.date ?? `${time.dateTime!.slice(0, 19)}Z`)

/**
 * A merge patch of a series like the api applies it: exceptions and cancellations move with the
 * start; those that match no occurrence any more are dropped (their old recurrence ids returned).
 * `recurrence: null` leaves a single event.
 */
function patchSeries(
  series: SeriesRecord,
  patch: components['schemas']['UpdateEventRequest'],
  warnings: Warning[],
): string[] {
  const before = series.master
  const zone = before.start.timeZone ?? mockCalendar.defaultTimeZone
  const start = patch.start ? resolveTime(patch.start, zone, 'start', warnings) : before.start
  const end = patch.end
    ? resolveTime(patch.end, start.timeZone ?? zone, 'end', warnings)
    : before.end
  series.master = {
    ...before,
    title: patch.title ?? before.title,
    description: text(patch.description, before.description),
    location: text(patch.location, before.location),
    categories: patch.categories ?? before.categories,
    start,
    end,
    allDay: Boolean(start.date),
    recurrence: patch.recurrence ? storeRecurrence(patch.recurrence, start) : before.recurrence,
    sequence: (before.sequence ?? 0) + 1,
  }
  series.version = (series.version ?? 1) + 1

  const ids = new Set(mockSeriesDates(series).map((o) => o.recurrenceId))
  const delta = wallClock(start) - wallClock(before.start)
  const dropped: string[] = []
  const move = (id: string): string | null => {
    let moved: string | null = null
    if (patch.recurrence !== null && Boolean(start.date) === Boolean(before.start.date)) {
      if (start.date) moved = new Date(Date.parse(id) + delta).toISOString().slice(0, 10)
      else {
        const local = new Date(Date.parse(id)).toLocaleString('sv-SE', { timeZone: zone })
        const wall = new Date(Date.parse(`${local.replace(' ', 'T')}Z`) + delta)
        moved = mockResolveWallTime(wall.toISOString().slice(0, 19), start.timeZone ?? zone).utc
      }
    }
    if (moved && ids.has(moved)) return moved
    dropped.push(id)
    return null
  }
  series.cancelled = series.cancelled.map(move).filter((id) => id !== null)
  series.exceptions = Object.fromEntries(
    Object.entries(series.exceptions ?? {})
      .map(([id, exception]) => [move(id), exception] as const)
      .filter(([id]) => id !== null),
  )
  if (patch.recurrence === null) {
    const single: CalendarEvent = { ...series.master, etag: mockSeriesEtag(series) }
    delete single.recurrence
    mockCalendars.series = mockCalendars.series.filter((s) => s !== series)
    mockCalendars.events.push(single)
  }
  return dropped.sort()
}

/** The api's answer to a series change (`master` without its rule after `recurrence: null`). */
function seriesResult(series: SeriesRecord, warnings: Warning[], dropped: string[]): CalendarEvent {
  const single = mockCalendars.events.find((e) => e.id === series.master.id)
  return {
    ...(single ?? series.master),
    etag: mockSeriesEtag(series),
    ...(warnings.length ? { warnings } : {}),
    ...(dropped.length ? { droppedExceptions: dropped } : {}),
  }
}

/**
 * Stateful handlers for single events and series (create, read, merge-patch, delete, occurrence
 * changes, split) with ETags and `If-Match`, levels, frozen calendars and DST-gap warnings.
 */
export function eventHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  return [
    // Before `/events/{id}`: MSW takes the first match.
    http.get('/api/v1/events/search', ({ query, response }) => {
      const q = (query.get('q') ?? '').trim()
      if (q.length < 2)
        return response.untyped(problem('validation_failed', 400, '/api/v1/events/search'))
      const words = fold(q).split(/\s+/)
      const now = new Date().toISOString()
      const startOf = (e: CalendarEvent) => e.start.utc ?? `${e.start.date}T00:00:00Z`
      const endOf = (e: CalendarEvent) => e.end.utc ?? `${e.end.date}T00:00:00Z`
      const matches = (e: CalendarEvent) => {
        const terms = fold([e.title, e.description, e.location].join(' ')).split(/[^\p{L}\p{N}]+/u)
        return words.every((w) => terms.some((term) => term.startsWith(w)))
      }
      // A series once: its next occurrence, or the last one.
      const candidates = [
        ...mockCalendars.events,
        ...mockCalendars.series.flatMap((s) => {
          const all = mockOccurrences(s).filter(matches)
          const shown = all.find((o) => endOf(o) >= now) ?? all.at(-1)
          return shown ? [shown] : []
        }),
      ].filter((e) => atLeast(e.myLevel, 'read') && matches(e))
      const by = (a: CalendarEvent, b: CalendarEvent) => startOf(a).localeCompare(startOf(b))
      const items = [
        ...candidates.filter((e) => endOf(e) >= now).sort(by),
        ...candidates.filter((e) => endOf(e) < now).sort((a, b) => by(b, a)),
      ]
      const limit = Number(query.get('limit') ?? 25)
      return response(200).json({ items: items.slice(0, limit), truncated: items.length > limit })
    }),
    http.get('/api/v1/events/categories', ({ response }) => {
      const names = [...mockCalendars.events, ...mockCalendars.series.map((s) => s.master)]
        .filter((e) => atLeast(e.myLevel, 'read'))
        .flatMap((e) => e.categories ?? [])
      const unique = new Map(names.map((n) => [n.toLowerCase(), n]))
      return response(200).json({ items: [...unique.values()].sort((a, b) => a.localeCompare(b)) })
    }),
    http.get('/api/v1/me/event-filter', ({ response }) => {
      const body = filterOf()
      return response(200).json(body, { headers: { ETag: body.etag } })
    }),
    http.put('/api/v1/me/event-filter', async ({ request, response }) => {
      const failed = checkIfMatch(request, filterOf().etag, '/api/v1/me/event-filter')
      if (failed) return response.untyped(failed)
      const { categories } = await request.json()
      mockCalendars.filter = {
        categories: categories ?? [],
        version: mockCalendars.filter.version + 1,
      }
      const body = filterOf()
      return response(200).json(body, { headers: { ETag: body.etag } })
    }),
    http.post('/api/v1/events', async ({ request }) => {
      const body = await request.json()
      const instance = '/api/v1/events'
      const calendar = mockCalendars.calendars.find((c) => c.id === body.calendarId)
      if (!calendar) return problem('not_found', 404, instance)
      if (!atLeast(calendar.myLevel, 'contribute')) {
        return problem('insufficient_permission', 403, instance)
      }
      if (calendar.frozen) return problem('calendar_frozen', 409, instance)
      const zone = body.start?.timeZone ?? calendar.defaultTimeZone ?? mockCalendar.defaultTimeZone
      const warnings: Warning[] = []
      const id = crypto.randomUUID()
      const event: CalendarEvent = {
        ...mockEvent,
        id,
        uid: body.uid ?? `${id}@scalenderplus`,
        calendarId: calendar.id,
        title: body.title ?? '',
        ...(body.coverTitle?.trim() ? { coverTitle: body.coverTitle.trim() } : {}),
        description: body.description || null,
        location: body.location || null,
        url: body.url ?? null,
        status: body.status ?? 'confirmed',
        transparency: body.transparency ?? 'opaque',
        color: body.color?.toLowerCase() ?? null,
        categories: body.categories ?? [],
        start: resolveTime(body.start, zone, 'start', warnings),
        end: resolveTime(body.end, zone, 'end', warnings),
        allDay: Boolean(body.start?.date),
        myLevel: 'manage',
        sequence: 0,
        etag: nextEtag(id),
      }
      if (body.recurrence) {
        const series: SeriesRecord = {
          master: { ...event, recurrence: storeRecurrence(body.recurrence, event.start) },
          cancelled: [],
        }
        mockCalendars.series.push(series)
        return json(seriesResult(series, warnings, []), 201, mockSeriesEtag(series))
      }
      mockCalendars.events.push(event)
      return json({ ...event, warnings: warnings.length ? warnings : undefined }, 201, event.etag!)
    }),
    http.get('/api/v1/events/{id}', ({ params }) => {
      const event = mockCalendars.events.find((e) => e.id === params.id)
      const series = findSeries(params.id)
      if (series) {
        const etag = mockSeriesEtag(series)
        return json({ ...series.master, etag }, 200, etag)
      }
      return event
        ? json(event, 200, event.etag ?? undefined)
        : problem('not_found', 404, `/api/v1/events/${params.id}`)
    }),
    http.patch('/api/v1/events/{id}', async ({ params, request }) => {
      const instance = `/api/v1/events/${params.id}`
      const index = mockCalendars.events.findIndex((e) => e.id === params.id)
      const series = findSeries(params.id)
      const event = index >= 0 ? mockCalendars.events[index] : series?.master
      if (!event) return problem('not_found', 404, instance)
      if (!atLeast(event.myLevel, 'edit')) return problem('insufficient_permission', 403, instance)
      const etag = series ? mockSeriesEtag(series) : (event.etag ?? '')
      const patch = (await request.json()) as components['schemas']['UpdateEventRequest']
      if (patch.title === mockConflictTitle && !conflicted.has(event.id)) {
        // Someone else changed the event a moment ago.
        conflicted.add(event.id)
        const changed = { ...event, location: 'Pitch 3', etag: nextEtag(event.id) }
        if (series) {
          series.master = changed
          series.version = (series.version ?? 1) + 1
        } else mockCalendars.events[index] = changed
        return problem('precondition_failed', 412, instance)
      }
      const failed = checkIfMatch(request, etag, instance)
      if (failed) return failed
      const zone = event.start.timeZone ?? mockCalendar.defaultTimeZone
      const warnings: Warning[] = []
      if (series) {
        const dropped = patchSeries(series, patch, warnings)
        return json(seriesResult(series, warnings, dropped), 200, mockSeriesEtag(series))
      }
      const start = patch.start ? resolveTime(patch.start, zone, 'start', warnings) : event.start
      const end = patch.end
        ? resolveTime(patch.end, start.timeZone ?? zone, 'end', warnings)
        : event.end
      const updated: CalendarEvent = {
        ...event,
        title: patch.title ?? event.title,
        ...coverTitle(patch, event.coverTitle),
        description: text(patch.description, event.description),
        location: text(patch.location, event.location),
        categories: patch.categories ?? event.categories,
        start,
        end,
        allDay: Boolean(start.date),
        sequence: (event.sequence ?? 0) + (patch.start || patch.end ? 1 : 0),
        etag: nextEtag(event.id),
      }
      if (patch.recurrence) {
        const created: SeriesRecord = {
          master: { ...updated, recurrence: storeRecurrence(patch.recurrence, start) },
          cancelled: [],
        }
        mockCalendars.events.splice(index, 1)
        mockCalendars.series.push(created)
        return json(seriesResult(created, warnings, []), 200, mockSeriesEtag(created))
      }
      mockCalendars.events[index] = updated
      return json(
        { ...updated, warnings: warnings.length ? warnings : undefined },
        200,
        updated.etag!,
      )
    }),
    http.delete('/api/v1/events/{id}', ({ params, request }) => {
      const instance = `/api/v1/events/${params.id}`
      const event = mockCalendars.events.find((e) => e.id === params.id)
      const series = findSeries(params.id)
      const target = event ?? series?.master
      if (!target) return problem('not_found', 404, instance)
      if (!atLeast(target.myLevel, 'edit')) return problem('insufficient_permission', 403, instance)
      const failed = checkIfMatch(
        request,
        series ? mockSeriesEtag(series) : (target.etag ?? ''),
        instance,
      )
      if (failed) return failed
      mockCalendars.events = mockCalendars.events.filter((e) => e.id !== params.id)
      mockCalendars.series = mockCalendars.series.filter((s) => s.master.id !== params.id)
      return new Response(null, { status: 204 })
    }),
    http.patch('/api/v1/events/{id}/occurrences/{recurrenceId}', async ({ params, request }) => {
      const instance = `/api/v1/events/${params.id}/occurrences/${params.recurrenceId}`
      const series = findSeries(params.id)
      const occurrence = series
        ? mockOccurrences(series).find((o) => o.recurrenceId === params.recurrenceId)
        : undefined
      if (!series || !occurrence) return problem('not_found', 404, instance)
      if (!atLeast(series.master.myLevel, 'edit')) {
        return problem('insufficient_permission', 403, instance)
      }
      const failed = checkIfMatch(request, mockSeriesEtag(series), instance)
      if (failed) return failed
      const patch = (await request.json()) as components['schemas']['UpdateOccurrenceRequest']
      const zone = occurrence.start.timeZone ?? mockCalendar.defaultTimeZone
      const warnings: Warning[] = []
      const exception: Partial<CalendarEvent> = {
        ...series.exceptions?.[params.recurrenceId],
        ...(patch.title != null ? { title: patch.title } : {}),
        ...(patch.description != null ? { description: patch.description || null } : {}),
        ...(patch.location != null ? { location: patch.location || null } : {}),
        ...(patch.start ? { start: resolveTime(patch.start, zone, 'start', warnings) } : {}),
        ...(patch.end ? { end: resolveTime(patch.end, zone, 'end', warnings) } : {}),
      }
      if ('coverTitle' in patch) {
        const value = occurrenceCoverTitle(patch.coverTitle, series.master.coverTitle)
        if (value === undefined) delete exception.coverTitle
        else exception.coverTitle = value
      }
      series.exceptions = { ...series.exceptions, [params.recurrenceId]: exception }
      series.version = (series.version ?? 1) + 1
      const updated = mockOccurrences(series).find((o) => o.recurrenceId === params.recurrenceId)
      const etag = mockSeriesEtag(series)
      return json({ ...updated, warnings: warnings.length ? warnings : undefined, etag }, 200, etag)
    }),
    http.delete('/api/v1/events/{id}/occurrences/{recurrenceId}', ({ params, request }) => {
      const instance = `/api/v1/events/${params.id}/occurrences/${params.recurrenceId}`
      const series = findSeries(params.id)
      if (!series || !mockOccurrences(series).some((o) => o.recurrenceId === params.recurrenceId)) {
        return problem('not_found', 404, instance)
      }
      const failed = checkIfMatch(request, mockSeriesEtag(series), instance)
      if (failed) return failed
      series.cancelled = [...series.cancelled, params.recurrenceId]
      series.version = (series.version ?? 1) + 1
      return new Response(null, { status: 204, headers: { ETag: mockSeriesEtag(series) } })
    }),
    http.post('/api/v1/events/{id}/split', async ({ params, request }) => {
      const instance = `/api/v1/events/${params.id}/split`
      const series = findSeries(params.id)
      const body = await request.json()
      if (!series) return problem('not_found', 404, instance)
      const failed = checkIfMatch(request, mockSeriesEtag(series), instance)
      if (failed) return failed
      const all = mockSeriesDates(series)
      const recurrenceId = body.recurrenceId ?? ''
      const occurrence = all.find((o) => o.recurrenceId === recurrenceId)
      if (!occurrence) return problem('not_found', 404, instance)
      const { start, recurrence } = series.master
      const at = occurrence.start.date ?? occurrence.start.dateTime!
      const time = (value: EventTime) => value.dateTime?.slice(10, 19)
      const isExtra = recurrence!.rdates?.includes(at)
      if (occurrence === all[0] || isExtra || time(occurrence.start) !== time(start)) {
        return problem('bad_request', 400, instance)
      }

      const id = crypto.randomUUID()
      const rrule = recurrence!.rrule
      const count = /COUNT=(\d+)/.exec(rrule)?.[1]
      const startDate = (start.date ?? start.dateTime!).slice(0, 10)
      const earlier = mockRuleDates(rrule, startDate).filter((d) => d < at.slice(0, 10)).length
      const until = start.date
        ? new Date(Date.parse(at) - 86_400_000).toISOString().slice(0, 10)
        : new Date(Date.parse(recurrenceId) - 1000).toISOString().replace('.000Z', 'Z')
      const later = (key: string) => key >= recurrenceId
      const part = (values: string[] | null | undefined, after: boolean) =>
        (values ?? []).filter((v) => v >= at === after)
      const exceptions = Object.entries(series.exceptions ?? {})
      const created: SeriesRecord = {
        master: {
          ...series.master,
          id,
          uid: `${id}@scalenderplus`,
          relatedTo: series.master.uid,
          start: occurrence.start,
          end: occurrence.end,
          recurrence: {
            rrule: count ? mockRuleWithEnd(rrule, `COUNT=${Number(count) - earlier}`) : rrule,
            rdates: part(recurrence!.rdates, true),
            exdates: part(recurrence!.exdates, true),
          },
        },
        cancelled: series.cancelled.filter(later),
        exceptions: Object.fromEntries(exceptions.filter(([key]) => later(key))),
      }
      series.master = {
        ...series.master,
        recurrence: {
          rrule: mockRuleWithEnd(
            rrule,
            count ? `COUNT=${earlier}` : `UNTIL=${until.replace(/[-:]/g, '')}`,
          ),
          rdates: part(recurrence!.rdates, false),
          exdates: part(recurrence!.exdates, false),
        },
      }
      series.cancelled = series.cancelled.filter((key) => !later(key))
      series.exceptions = Object.fromEntries(exceptions.filter(([key]) => !later(key)))
      series.version = (series.version ?? 1) + 1
      mockCalendars.series.push(created)
      const warnings: Warning[] = []
      const dropped = patchSeries(created, body, warnings)
      return json(seriesResult(created, warnings, dropped), 201, mockSeriesEtag(created))
    }),
  ]
}
