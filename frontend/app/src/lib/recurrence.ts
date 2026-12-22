import { Temporal } from 'temporal-polyfill'
import type { components } from '@scalenderplus/api-client'

type RecurrenceRequest = components['schemas']['EventRecurrenceRequest']
type RecurrenceResponse = components['schemas']['EventRecurrenceResponse']

/** iCalendar weekday codes, Monday first (index + 1 = Temporal's `dayOfWeek`). */
export const weekdayCodes = ['MO', 'TU', 'WE', 'TH', 'FR', 'SA', 'SU'] as const
export type WeekdayCode = (typeof weekdayCodes)[number]
const workdays: readonly WeekdayCode[] = weekdayCodes.slice(0, 5)

export type Frequency = 'daily' | 'weekly' | 'monthly' | 'yearly'
/** Monthly rules follow the start: its day, its nth weekday, its last weekday or the last day. */
export type MonthlyMode = 'day' | 'nth' | 'last' | 'lastDay'
export type RepeatPreset = 'none' | 'daily' | 'weekly' | 'weekdays' | 'monthly' | 'yearly'

/**
 * Values of the recurrence editor: the rules it can build. Any other rule of the api (e.g. with
 * `BYSETPOS`) is `raw`: kept as it is unless the user picks another one.
 */
export interface RecurrenceValues {
  freq: 'none' | 'raw' | Frequency
  /** Text of the number input. */
  interval: string
  /** Weekly rules: the chosen weekdays, always including the one of {@link anchor}. */
  weekdays: WeekdayCode[]
  monthly: MonthlyMode
  end: 'never' | 'until' | 'count'
  /** Last possible date (inclusive, in the event's zone). */
  until: string
  count: string
  weekStart: WeekdayCode
  /** The date the values were made for; {@link alignTo} moves them to another start date. */
  anchor: string
  /** Days from the anchor to the start date (an occurrence moved on its own is off its rule). */
  offset: number
  /** The stored rule has no `BY…` parts: it follows the start by itself. */
  implicit: boolean
  /** The stored rule when the editor cannot build it. */
  raw: string
}

const plainDate = (value: string) => Temporal.PlainDate.from(value)
const isDate = (value: string) => /^\d{4}-\d{2}-\d{2}$/.test(value)
const codeOf = (date: Temporal.PlainDate) => weekdayCodes[date.dayOfWeek - 1]!
const sorted = (days: Iterable<WeekdayCode>) => {
  const set = new Set(days)
  return weekdayCodes.filter((d) => set.has(d))
}
/** Which one of its weekday in the month a date is (1–5). */
const ordinalOf = (date: Temporal.PlainDate) => Math.ceil(date.day / 7)
const isLastWeekday = (date: Temporal.PlainDate) => date.day + 7 > date.daysInMonth

/** The parts of an RRULE by upper-case name. */
export function ruleParts(rrule: string): Record<string, string> {
  return Object.fromEntries(
    rrule
      .replace(/^RRULE:/i, '')
      .split(';')
      .map((part) => part.split('='))
      .map(([name, value]) => [(name ?? '').toUpperCase(), (value ?? '').toUpperCase()]),
  )
}

export function noRecurrence(startDate: string): RecurrenceValues {
  return {
    freq: 'none',
    interval: '1',
    weekdays: isDate(startDate) ? [codeOf(plainDate(startDate))] : [],
    monthly: 'day',
    end: 'never',
    until: '',
    count: '10',
    weekStart: 'MO',
    anchor: startDate,
    offset: 0,
    implicit: false,
    raw: '',
  }
}

/** The monthly modes a date can stand for ("fifth Friday" is offered as "last Friday" only). */
export function monthlyModes(date: string): MonthlyMode[] {
  if (!isDate(date)) return ['day']
  const d = plainDate(date)
  return [
    'day',
    ...(ordinalOf(d) <= 4 ? ['nth' as const] : []),
    ...(isLastWeekday(d) ? ['last' as const] : []),
    ...(d.day === d.daysInMonth ? ['lastDay' as const] : []),
  ]
}

/** The values for another start date: the start's weekday moves along, the others stay. */
export function alignTo(r: RecurrenceValues, startDate: string): RecurrenceValues {
  if (!isDate(startDate) || !isDate(r.anchor)) return r
  const date = plainDate(startDate).subtract({ days: r.offset })
  const anchor = date.toString()
  if (anchor === r.anchor) return r
  const before = codeOf(plainDate(r.anchor))
  const modes = monthlyModes(anchor)
  const fallback = r.monthly === 'nth' ? 'last' : r.monthly === 'last' ? 'nth' : 'day'
  return {
    ...r,
    anchor,
    weekdays: sorted([...r.weekdays.filter((d) => d !== before), codeOf(date)]),
    monthly: modes.includes(r.monthly) ? r.monthly : fallback,
  }
}

/** The date `UNTIL` means in the event's zone: the last day an occurrence can start on. */
export function untilDate(until: string, timeZone?: string | null, startTime?: string): string {
  const date = `${until.slice(0, 4)}-${until.slice(4, 6)}-${until.slice(6, 8)}`
  if (until.length <= 8) return date
  const time = `${until.slice(9, 11)}:${until.slice(11, 13)}:${until.slice(13, 15)}`
  const wall =
    until.endsWith('Z') && timeZone
      ? Temporal.Instant.from(`${date}T${time}Z`).toZonedDateTimeISO(timeZone).toPlainDateTime()
      : Temporal.PlainDateTime.from(`${date}T${time}`)
  // Before that day's start time (a split series ends a second before the next one).
  const early = startTime && Temporal.PlainTime.compare(wall.toPlainTime(), startTime) < 0
  return wall
    .toPlainDate()
    .subtract({ days: early ? 1 : 0 })
    .toString()
}

/** Editor values of a stored rule. `anchor`: the original date of the occurrence (or the start). */
export function parseRecurrence(
  rrule: string,
  input: { anchor: string; startDate: string; startTime?: string; timeZone?: string | null },
): RecurrenceValues {
  const p = ruleParts(rrule)
  const date = plainDate(input.anchor)
  const base: RecurrenceValues = {
    ...noRecurrence(input.anchor),
    offset: date.until(input.startDate).days,
    interval: p.INTERVAL ?? '1',
    weekStart: (p.WKST as WeekdayCode | undefined) ?? 'MO',
    implicit: !p.BYDAY && !p.BYMONTHDAY && !p.BYMONTH && !p.BYSETPOS,
    ...(p.COUNT ? { end: 'count' as const, count: p.COUNT } : {}),
    ...(p.UNTIL
      ? { end: 'until' as const, until: untilDate(p.UNTIL, input.timeZone, input.startTime) }
      : {}),
  }
  const raw: RecurrenceValues = { ...base, freq: 'raw', raw: rrule, implicit: false }
  if (p.BYSETPOS) return raw
  switch (p.FREQ) {
    case 'DAILY':
      return base.implicit ? { ...base, freq: 'daily' } : raw
    case 'WEEKLY': {
      if (base.implicit) return { ...base, freq: 'weekly' }
      const days = sorted((p.BYDAY ?? '').split(',') as WeekdayCode[])
      return !p.BYMONTH && days.includes(codeOf(date))
        ? { ...base, freq: 'weekly', weekdays: days }
        : raw
    }
    case 'MONTHLY': {
      if (base.implicit) return { ...base, freq: 'monthly' }
      if (p.BYMONTH || (p.BYDAY && p.BYMONTHDAY)) return raw
      const mode = monthlyModes(input.anchor).find((m) => {
        const [name, value] = monthlyPart(m, date)
        return p[name] === value
      })
      return mode ? { ...base, freq: 'monthly', monthly: mode } : raw
    }
    case 'YEARLY':
      return base.implicit ||
        (p.BYMONTH === String(date.month) && p.BYMONTHDAY === String(date.day) && !p.BYDAY)
        ? { ...base, freq: 'yearly' }
        : raw
    default:
      return raw
  }
}

function monthlyPart(
  mode: MonthlyMode,
  date: Temporal.PlainDate,
): ['BYMONTHDAY' | 'BYDAY', string] {
  if (mode === 'day') return ['BYMONTHDAY', String(date.day)]
  if (mode === 'lastDay') return ['BYMONTHDAY', '-1']
  return ['BYDAY', `${mode === 'last' ? -1 : ordinalOf(date)}${codeOf(date)}`]
}

/** The RRULE of the values for a start date (`''` when it does not repeat). */
export function toRRule(values: RecurrenceValues, startDate: string): string {
  if (values.freq === 'none') return ''
  if (values.freq === 'raw') return values.raw
  const r = alignTo(values, startDate)
  const interval = Number(r.interval)
  const parts = [`FREQ=${values.freq.toUpperCase()}`]
  if (interval !== 1) parts.push(`INTERVAL=${interval}`)
  if (r.end === 'count') parts.push(`COUNT=${Number(r.count)}`)
  if (r.end === 'until') parts.push(`UNTIL=${r.until.replaceAll('-', '')}`)
  if (r.freq === 'weekly') parts.push(`BYDAY=${r.weekdays.join(',')}`)
  if (r.freq === 'monthly') parts.push(monthlyPart(r.monthly, plainDate(r.anchor)).join('='))
  if (r.freq === 'weekly' && interval > 1 && r.weekStart !== 'MO') parts.push(`WKST=${r.weekStart}`)
  return parts.join(';')
}

/** Whether the user changed the rule itself (not merely the start it follows). */
export function ruleChanged(
  before: RecurrenceValues,
  after: RecurrenceValues,
  startDate: string,
): boolean {
  return toRRule(before, startDate) !== toRRule(after, startDate)
}

/**
 * Whether a change must send the rule: it was edited, or it names days (`BYDAY=TU`) and the start
 * moved to another one. Rules without `BY…` parts and `raw` ones stay as they are.
 */
export function mustSendRule(
  before: { recurrence: RecurrenceValues; startDate: string },
  after: { recurrence: RecurrenceValues; startDate: string },
): boolean {
  if (ruleChanged(before.recurrence, after.recurrence, after.startDate)) return true
  const { freq, implicit } = after.recurrence
  if (freq === 'none' || freq === 'raw' || implicit || after.startDate === before.startDate) {
    return false
  }
  return (
    freq === 'yearly' ||
    toRRule(before.recurrence, before.startDate) !== toRRule(after.recurrence, after.startDate)
  )
}

export function presetOf(r: RecurrenceValues): RepeatPreset | 'raw' | 'custom' {
  if (r.freq === 'none' || r.freq === 'raw') return r.freq
  if (Number(r.interval) !== 1) return 'custom'
  if (r.freq === 'weekly') {
    if (r.weekdays.length === 1) return 'weekly'
    return r.weekdays.join() === workdays.join() ? 'weekdays' : 'custom'
  }
  if (r.freq === 'monthly') return r.monthly === 'day' ? 'monthly' : 'custom'
  return r.freq
}

/** The values of a preset; how the series ends is kept. */
export function applyPreset(r: RecurrenceValues, preset: RepeatPreset): RecurrenceValues {
  const day = isDate(r.anchor) ? [codeOf(plainDate(r.anchor))] : []
  return {
    ...r,
    freq: preset === 'weekdays' ? 'weekly' : preset,
    interval: '1',
    weekdays: preset === 'weekdays' ? [...workdays] : day,
    monthly: 'day',
    implicit: false,
  }
}

export const isWorkday = (date: string) =>
  isDate(date) && workdays.includes(codeOf(plainDate(date)))

export const weekdayOf = (date: string) => (isDate(date) ? codeOf(plainDate(date)) : null)

/** A sensible first "ends on" date for a rule. */
export function defaultUntil(r: RecurrenceValues): string {
  if (!isDate(r.anchor)) return ''
  const length =
    r.freq === 'yearly' ? { years: 5 } : r.freq === 'daily' ? { months: 1 } : { months: 6 }
  return plainDate(r.anchor).add(length).toString()
}

export type RecurrenceErrors = Partial<Record<'interval' | 'until' | 'count', true>>

const wholeNumber = (value: string, max: number) =>
  /^\d+$/.test(value.trim()) && Number(value) >= 1 && Number(value) <= max

/** The invalid inputs (limits of the api: `INTERVAL` ≤ 1000, `COUNT` ≤ 5000). */
export function recurrenceErrors(r: RecurrenceValues, startDate: string): RecurrenceErrors {
  if (r.freq === 'none' || r.freq === 'raw') return {}
  const { anchor } = alignTo(r, startDate)
  return {
    ...(wholeNumber(r.interval, 1000) ? {} : { interval: true }),
    ...(r.end === 'count' && !wholeNumber(r.count, 5000) ? { count: true } : {}),
    ...(r.end === 'until' && (!isDate(r.until) || r.until < anchor) ? { until: true } : {}),
  }
}

/** Whether the rule can fall on `date`, leaving the interval aside. */
function fits(r: RecurrenceValues, date: Temporal.PlainDate): boolean {
  const anchor = plainDate(r.anchor)
  switch (r.freq) {
    case 'weekly':
      return r.weekdays.includes(codeOf(date))
    case 'monthly':
      if (r.monthly === 'day') return date.day === anchor.day
      if (r.monthly === 'lastDay') return date.day === date.daysInMonth
      if (codeOf(date) !== codeOf(anchor)) return false
      return r.monthly === 'last' ? isLastWeekday(date) : ordinalOf(date) === ordinalOf(anchor)
    case 'yearly':
      return date.month === anchor.month && date.day === anchor.day
    default:
      return true
  }
}

/** Whether the interval of a series starting on `start` includes the period of `date`. */
function inInterval(r: RecurrenceValues, start: Temporal.PlainDate, date: Temporal.PlainDate) {
  const interval = Number(r.interval)
  if (interval === 1) return true
  const months = (d: Temporal.PlainDate) => d.year * 12 + d.month
  const weekOf = (d: Temporal.PlainDate) =>
    d.subtract({ days: (d.dayOfWeek - 1 - weekdayCodes.indexOf(r.weekStart) + 7) % 7 })
  const periods = {
    daily: () => start.until(date).days,
    weekly: () => weekOf(start).until(weekOf(date)).days / 7,
    monthly: () => months(date) - months(start),
    yearly: () => date.year - start.year,
  }
  return r.freq === 'none' || r.freq === 'raw' || periods[r.freq]() % interval === 0
}

/**
 * The occurrences of a rule from its first one (`start`, which always counts) before `date`: what a
 * split leaves to the original series of a `COUNT` rule.
 */
export function countBefore(r: RecurrenceValues, start: string, date: string): number {
  const first = plainDate(start)
  const end = plainDate(date)
  let n = 0
  for (let d = first; Temporal.PlainDate.compare(d, end) < 0; d = d.add({ days: 1 })) {
    if (d === first || (fits(r, d) && inInterval(r, first, d))) n++
  }
  return n
}

/**
 * The first date of a series whose rule changed: the start always counts as an occurrence, so it
 * must be one of the new rule. `current` is the series' start, `shifted` that start moved by as
 * much as the edited occurrence.
 */
export function firstDate(r: RecurrenceValues, current: string, shifted: string): string {
  const preferred = r.freq === 'weekly' && r.weekdays.length > 1 ? [current, shifted] : [shifted]
  const match = preferred.find((d) => fits(r, plainDate(d)))
  if (match) return match
  let d = plainDate(r.freq === 'weekly' ? current : shifted)
  if (r.freq === 'monthly' || r.freq === 'yearly') d = d.with({ day: 1 })
  // Feb 29 is the rarest date a rule can name (at most eight years apart).
  for (let i = 0; i < 8 * 366; i++, d = d.add({ days: 1 })) if (fits(r, d)) return d.toString()
  return shifted
}

/**
 * The `recurrence` member with the series' extra and excluded dates (they are replaced together
 * with the rule), moved like the start and without those before it. Starts are wall clock
 * (`YYYY-MM-DDTHH:MM:SS`) or dates.
 */
export function withSeriesDates(
  rrule: string,
  source: RecurrenceResponse | null | undefined,
  oldStart: string,
  newStart: string,
): RecurrenceRequest {
  const timed = newStart.length > 10
  const move = (value: string) => {
    if (timed && oldStart.length > 10) {
      const delta = Temporal.PlainDateTime.from(oldStart).until(newStart)
      return Temporal.PlainDateTime.from(value).add(delta).toString({ smallestUnit: 'second' })
    }
    const delta = plainDate(oldStart.slice(0, 10)).until(newStart.slice(0, 10))
    const date = plainDate(value.slice(0, 10)).add(delta).toString()
    return timed ? date + newStart.slice(10) : date
  }
  const dates = (values: string[] | null | undefined) =>
    (values ?? []).map(move).filter((v) => v >= newStart)
  const rdates = dates(source?.rdates)
  const exdates = dates(source?.exdates)
  return {
    rrule,
    ...(rdates.length ? { rdates } : {}),
    ...(exdates.length ? { exdates } : {}),
  }
}

/** The recurrence of a series that ends before the occurrence originally at `start` (wall clock). */
export function endBefore(
  source: RecurrenceResponse,
  occurrence: { recurrenceId: string; start: string },
): RecurrenceRequest {
  const { recurrenceId, start } = occurrence
  const until =
    recurrenceId.length > 10
      ? Temporal.Instant.from(recurrenceId).subtract({ seconds: 1 }).toString()
      : plainDate(recurrenceId).subtract({ days: 1 }).toString()
  const kept = source.rrule.split(';').filter((p) => !/^(COUNT|UNTIL)=/i.test(p))
  const earlier = (values: string[] | null | undefined) => (values ?? []).filter((v) => v < start)
  return {
    rrule: [...kept, `UNTIL=${until.replace(/[-:]/g, '')}`].join(';'),
    rdates: earlier(source.rdates),
    exdates: earlier(source.exdates),
  }
}
