import { Temporal } from 'temporal-polyfill'
import type { components, EventResponse } from '@scalenderplus/api-client'
import {
  alignTo,
  countBefore,
  firstDate,
  mustSendRule,
  noRecurrence,
  parseRecurrence,
  toRRule,
  withSeriesDates,
  type RecurrenceValues,
} from './recurrence'

type CreateEventRequest = components['schemas']['CreateEventRequest']
type UpdateEventRequest = components['schemas']['UpdateEventRequest']
type SplitEventRequest = components['schemas']['SplitEventRequest']
type UpdateOccurrenceRequest = components['schemas']['UpdateOccurrenceRequest']
type EventTimeRequest = components['schemas']['EventTimeRequest']

/**
 * Values of the event dialog. Timed events are wall times in one IANA zone (api.md: one zone per
 * event); all-day events are dates with an **inclusive** last day here (the api's end is exclusive).
 */
export interface EventFormValues {
  title: string
  /** What busy-only viewers see instead of "Busy" (privacy-levels.md §5); empty: none. */
  coverTitle: string
  calendarId: string
  allDay: boolean
  startDate: string
  startTime: string
  endDate: string
  endTime: string
  timeZone: string
  location: string
  description: string
  categories: string[]
  recurrence: RecurrenceValues
}

const plusDays = (date: string, days: number) =>
  Temporal.PlainDate.from(date).add({ days }).toString()

/** `HH:MM` of a wall-clock date-time (`YYYY-MM-DDTHH:MM[:SS]`). */
const timeOf = (dateTime: string) => dateTime.slice(11, 16)

/** The start as the api's wall clock (`YYYY-MM-DDTHH:MM:SS`) or date (all-day). */
const startOf = (event: Pick<EventResponse, 'start'>) =>
  event.start.date ?? (event.start.dateTime ?? '').slice(0, 19)

/** The original start of an occurrence (from its recurrence id): wall clock, or date (all-day). */
export function originalStart(
  event: Pick<EventResponse, 'start' | 'allDay' | 'recurrenceId'>,
): string {
  const zone = event.start.timeZone
  if (!event.recurrenceId) return startOf(event)
  if (event.allDay || !zone) return event.recurrenceId.slice(0, 10)
  return Temporal.Instant.from(event.recurrenceId)
    .toZonedDateTimeISO(zone)
    .toPlainDateTime()
    .toString({ smallestUnit: 'second' })
}

/** Values of a new event from a selected range (FullCalendar's `startStr`/`endStr`). */
export function newEventValues(input: {
  calendarId: string
  timeZone: string
  start: string
  end?: string
  allDay: boolean
}): EventFormValues {
  const base = {
    title: '',
    coverTitle: '',
    calendarId: input.calendarId,
    timeZone: input.timeZone,
    categories: [],
  }
  const startDate = input.start.slice(0, 10)
  const recurrence = noRecurrence(startDate)
  if (input.allDay) {
    // A selection's end is exclusive; the form shows the last day.
    const end = input.end ? plusDays(input.end.slice(0, 10), -1) : startDate
    return {
      ...base,
      allDay: true,
      startDate,
      startTime: '09:00',
      endDate: end < startDate ? startDate : end,
      endTime: '10:00',
      location: '',
      description: '',
      recurrence,
    }
  }
  const start = Temporal.PlainDateTime.from(input.start.slice(0, 16))
  const end = input.end
    ? Temporal.PlainDateTime.from(input.end.slice(0, 16))
    : start.add({ hours: 1 })
  return {
    ...base,
    allDay: false,
    startDate,
    startTime: timeOf(start.toString()),
    endDate: end.toPlainDate().toString(),
    endTime: timeOf(end.toString()),
    location: '',
    description: '',
    recurrence,
  }
}

/** What the form needs of an event (imported entries have no more than this). */
export type EventContent = Pick<
  EventResponse,
  'title' | 'calendarId' | 'location' | 'description' | 'allDay' | 'start' | 'end'
> &
  Partial<Pick<EventResponse, 'coverTitle' | 'categories' | 'recurrence' | 'recurrenceId'>>

/** Values of an existing event (or occurrence) in its own zone. */
export function eventValues(event: EventContent, fallbackZone: string): EventFormValues {
  const base = {
    title: event.title ?? '',
    coverTitle: event.coverTitle ?? '',
    calendarId: event.calendarId,
    location: event.location ?? '',
    description: event.description ?? '',
    categories: [...(event.categories ?? [])],
  }
  const recurrenceFrom = (startDate: string) => {
    if (!event.recurrence?.rrule) return noRecurrence(startDate)
    const original = originalStart(event)
    return parseRecurrence(event.recurrence.rrule, {
      anchor: original.slice(0, 10),
      startDate,
      startTime: original.length > 10 ? timeOf(original) : undefined,
      timeZone: event.start.timeZone,
    })
  }
  if (event.allDay) {
    const startDate = event.start.date ?? ''
    const endDate = event.end.date ? plusDays(event.end.date, -1) : startDate
    return {
      ...base,
      allDay: true,
      startDate,
      startTime: '09:00',
      endDate: endDate < startDate ? startDate : endDate,
      endTime: '10:00',
      timeZone: event.start.timeZone ?? fallbackZone,
      recurrence: recurrenceFrom(startDate),
    }
  }
  const start = event.start.dateTime ?? ''
  const end = event.end.dateTime ?? ''
  return {
    ...base,
    allDay: false,
    startDate: start.slice(0, 10),
    startTime: timeOf(start),
    endDate: end.slice(0, 10),
    endTime: timeOf(end),
    timeZone: event.start.timeZone ?? fallbackZone,
    recurrence: recurrenceFrom(start.slice(0, 10)),
  }
}

/** The api times of the form: dates with an exclusive end, or wall times in the chosen zone. */
export function eventTimes(v: EventFormValues): { start: EventTimeRequest; end: EventTimeRequest } {
  if (v.allDay) return { start: { date: v.startDate }, end: { date: plusDays(v.endDate, 1) } }
  return {
    start: { dateTime: `${v.startDate}T${v.startTime}:00`, timeZone: v.timeZone },
    end: { dateTime: `${v.endDate}T${v.endTime}:00`, timeZone: v.timeZone },
  }
}

/** Whether the end is not after the start (all-day: the last day before the first). */
export function endBeforeStart(v: EventFormValues): boolean {
  if (v.allDay) return v.endDate < v.startDate
  return `${v.endDate}T${v.endTime}` <= `${v.startDate}T${v.startTime}`
}

/** `POST /events` body of the form (empty texts left out). */
export function toCreateRequest(v: EventFormValues): CreateEventRequest {
  const rrule = toRRule(v.recurrence, v.startDate)
  return {
    calendarId: v.calendarId,
    title: v.title.trim(),
    ...(v.coverTitle.trim() ? { coverTitle: v.coverTitle.trim() } : {}),
    ...eventTimes(v),
    ...(v.location.trim() ? { location: v.location.trim() } : {}),
    ...(v.description.trim() ? { description: v.description.trim() } : {}),
    ...(v.categories.length ? { categories: v.categories } : {}),
    ...(rrule ? { recurrence: { rrule } } : {}),
  }
}

/** Whether two category lists differ (in any order: the order has no meaning). */
export function categoriesChanged(a: readonly string[], b: readonly string[]): boolean {
  return a.length !== b.length || a.some((c) => !b.includes(c))
}

const timeFields = ['allDay', 'startDate', 'startTime', 'endDate', 'endTime', 'timeZone'] as const

/**
 * JSON Merge Patch of the changed members (api.md: absent members stay; an empty `description` or
 * `location` or an empty list of `categories` removes them, a cleared cover title is sent as
 * `null`). Times are sent as a pair whenever one of them changed (switching between timed and
 * all-day needs both). `recurrence` is the new rule alone, `null` to stop repeating; for a series
 * see {@link toSeriesPatch} and {@link toSplitRequest}.
 */
export function toMergePatch(initial: EventFormValues, v: EventFormValues): UpdateEventRequest {
  const patch: UpdateEventRequest = {}
  if (v.title.trim() !== initial.title.trim()) patch.title = v.title.trim()
  if (v.coverTitle.trim() !== initial.coverTitle.trim()) {
    patch.coverTitle = v.coverTitle.trim() || null
  }
  if (v.location.trim() !== initial.location.trim()) patch.location = v.location.trim()
  if (v.description.trim() !== initial.description.trim()) patch.description = v.description.trim()
  if (categoriesChanged(initial.categories, v.categories)) patch.categories = v.categories
  const timesChanged = v.allDay
    ? (['allDay', 'startDate', 'endDate'] as const).some((k) => v[k] !== initial[k])
    : timeFields.some((k) => v[k] !== initial[k])
  if (timesChanged) Object.assign(patch, eventTimes(v))
  if (mustSendRule(initial, v)) {
    const rrule = toRRule(v.recurrence, v.startDate)
    patch.recurrence = rrule ? { rrule } : null
  }
  return patch
}

/**
 * The patch of one occurrence (the members `PATCH …/occurrences/{rid}` takes; categories belong to
 * the series, so the dialog doesn't offer "this event" once they changed).
 */
export function toOccurrencePatch(
  initial: EventFormValues,
  v: EventFormValues,
): UpdateOccurrenceRequest {
  const { title, coverTitle, location, description, start, end } = toMergePatch(initial, v)
  return Object.fromEntries(
    Object.entries({ title, coverTitle, location, description, start, end }).filter(
      ([, x]) => x !== undefined,
    ),
  )
}

/**
 * Whether "this and following" can be offered: an occurrence of the rule at the time of the series
 * (`master`), not an extra `rdate` and not shifted by a DST gap — the api answers `400` for those
 * (review 2026-10 F3).
 */
export function isRuleOccurrence(event: EventResponse, master: EventResponse): boolean {
  if (!event.recurrenceId || !master.recurrence?.rrule) return false
  const original = originalStart(event)
  if ((master.recurrence.rdates ?? []).some((d) => d.slice(0, 19) === original)) return false
  return original.slice(10) === startOf(master).slice(10)
}

/** Whether an occurrence is the first one of its series. */
export const isFirstOccurrence = (event: EventResponse, master: EventResponse) =>
  event.recurrenceId === (master.start.date ?? master.start.utc)

/**
 * New times of an event moved or resized in FullCalendar: its wall times there (`startStr`/`endStr`
 * in the view's zone) as wall times in the event's own zone; all-day events as dates.
 */
export function droppedTimes(input: {
  start: string
  end: string
  allDay: boolean
  viewZone: string
  eventZone: string
}): { start: EventTimeRequest; end: EventTimeRequest } {
  if (input.allDay) {
    return { start: { date: input.start.slice(0, 10) }, end: { date: input.end.slice(0, 10) } }
  }
  const convert = (value: string) =>
    Temporal.PlainDateTime.from(value.slice(0, 19))
      .toZonedDateTime(input.viewZone)
      .withTimeZone(input.eventZone)
      .toPlainDateTime()
      .toString({ smallestUnit: 'second' })
  return {
    start: { dateTime: convert(input.start), timeZone: input.eventZone },
    end: { dateTime: convert(input.end), timeZone: input.eventZone },
  }
}

/**
 * "All events" of a series edited from one occurrence: the series' first occurrence moves by the
 * same amount as this occurrence did, with the new duration.
 */
export function shiftSeriesTimes(
  master: EventResponse,
  before: EventFormValues,
  after: EventFormValues,
): { start: EventTimeRequest; end: EventTimeRequest } {
  const times = eventTimes(after)
  if (after.allDay !== before.allDay || after.allDay !== master.allDay) {
    // Switching kinds: the first occurrence's date with the new times.
    const first = (master.allDay ? master.start.date : master.start.dateTime?.slice(0, 10)) ?? ''
    const shifted = eventTimes({
      ...after,
      startDate: first,
      endDate: Temporal.PlainDate.from(first)
        .add(Temporal.PlainDate.from(after.startDate).until(after.endDate))
        .toString(),
    })
    return shifted
  }
  if (after.allDay) {
    const delta = Temporal.PlainDate.from(before.startDate).until(after.startDate)
    const length = Temporal.PlainDate.from(times.start.date!).until(times.end.date!)
    const start = Temporal.PlainDate.from(master.start.date ?? after.startDate).add(delta)
    return { start: { date: start.toString() }, end: { date: start.add(length).toString() } }
  }
  const wall = (date: string, time: string) => Temporal.PlainDateTime.from(`${date}T${time}`)
  const delta = wall(before.startDate, before.startTime).until(
    wall(after.startDate, after.startTime),
  )
  const length = wall(after.startDate, after.startTime).until(wall(after.endDate, after.endTime))
  const start = Temporal.PlainDateTime.from(master.start.dateTime ?? times.start.dateTime!).add(
    delta,
  )
  const second = { smallestUnit: 'second' } as const
  return {
    start: { dateTime: start.toString(second), timeZone: after.timeZone },
    end: { dateTime: start.add(length).toString(second), timeZone: after.timeZone },
  }
}

/**
 * "All events" of a series edited from one occurrence. A new rule starts on one of its own dates
 * (the start always counts as an occurrence) and keeps the extra and excluded dates.
 */
export function toSeriesPatch(
  master: EventResponse,
  before: EventFormValues,
  after: EventFormValues,
): UpdateEventRequest {
  const patch = toMergePatch(before, after)
  if (patch.start) Object.assign(patch, shiftSeriesTimes(master, before, after))
  if (!patch.recurrence) return patch

  const oldStart = startOf(master)
  let start = patch.start?.date ?? patch.start?.dateTime ?? oldStart
  const rule = alignTo(after.recurrence, after.startDate)
  const first = firstDate(rule, oldStart.slice(0, 10), start.slice(0, 10))
  const days = Temporal.PlainDate.from(start.slice(0, 10)).until(first).days
  if (days !== 0) {
    const move = (time: EventTimeRequest): EventTimeRequest =>
      time.date
        ? { date: plusDays(time.date, days) }
        : {
            dateTime: plusDays(time.dateTime!.slice(0, 10), days) + time.dateTime!.slice(10, 19),
            timeZone: time.timeZone,
          }
    patch.start = move(patch.start ?? master.start)
    patch.end = move(patch.end ?? master.end)
    start = first + start.slice(10)
  }
  patch.recurrence = withSeriesDates(patch.recurrence.rrule!, master.recurrence, oldStart, start)
  return patch
}

/** Whether the new series of a split takes the rest of an unchanged `COUNT`. */
export function keepsCount(before: RecurrenceValues, after: RecurrenceValues): boolean {
  return (
    before.freq !== 'raw' &&
    before.end === 'count' &&
    after.end === 'count' &&
    Number(before.count) === Number(after.count)
  )
}

/**
 * "This and following": the split at an occurrence with the changes of the new series. An
 * unchanged number of times stays the total: the new series gets what the earlier events leave.
 */
export function toSplitRequest(
  event: EventResponse,
  master: EventResponse,
  before: EventFormValues,
  after: EventFormValues,
): SplitEventRequest {
  const patch = toMergePatch(before, after)
  const original = originalStart(event)
  if (patch.start && event.modified) {
    // The new series starts at the original time: move that, not the occurrence's own time.
    const start = event.allDay ? { date: original } : { ...event.start, dateTime: original }
    Object.assign(patch, shiftSeriesTimes({ ...event, start }, before, after))
  }
  if (patch.recurrence) {
    let rule = after.recurrence
    if (keepsCount(before.recurrence, rule)) {
      const earlier = countBefore(
        before.recurrence,
        startOf(master).slice(0, 10),
        original.slice(0, 10),
      )
      rule = { ...rule, count: String(Math.max(1, Number(rule.count) - earlier)) }
    }
    patch.recurrence = withSeriesDates(
      toRRule(rule, after.startDate),
      master.recurrence,
      original,
      patch.start?.date ?? patch.start?.dateTime ?? original,
    )
  }
  return { recurrenceId: event.recurrenceId!, ...patch }
}
