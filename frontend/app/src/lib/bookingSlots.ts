import { Temporal } from 'temporal-polyfill'
import type { BookingSlotResponse } from '@scalendarplus/api-client'

/** Free times by the guest's local date (`yyyy-MM-dd`), each day in order. */
export function slotsByDate(slots: readonly BookingSlotResponse[], timeZone: string) {
  const days = new Map<string, BookingSlotResponse[]>()
  for (const slot of slots) {
    const date = Temporal.Instant.from(slot.start)
      .toZonedDateTimeISO(timeZone)
      .toPlainDate()
      .toString()
    days.set(date, [...(days.get(date) ?? []), slot])
  }
  return days
}

/** `yyyy-MM` of a date or month string plus `offset` months. */
export function addMonths(month: string, offset: number): string {
  return Temporal.PlainYearMonth.from(month.slice(0, 7)).add({ months: offset }).toString()
}

/** The weeks of a month as dates, `null` outside of it; `firstDay` 1 = Monday … 7 = Sunday. */
export function monthWeeks(month: string, firstDay = 1): (string | null)[][] {
  const ym = Temporal.PlainYearMonth.from(month)
  const first = ym.toPlainDate({ day: 1 })
  const lead = (first.dayOfWeek - firstDay + 7) % 7
  const cells: (string | null)[] = [
    ...Array.from({ length: lead }, () => null),
    ...Array.from({ length: ym.daysInMonth }, (_, i) => first.add({ days: i }).toString()),
  ]
  while (cells.length % 7 !== 0) cells.push(null)
  return Array.from({ length: cells.length / 7 }, (_, i) => cells.slice(i * 7, i * 7 + 7))
}

/**
 * The slot query of a month: a day more on both sides, because the guest's zone and the page's may
 * be a day apart; clipped to what can be booked. `null`: nothing of the month can.
 */
export function monthRange(month: string, firstDate: string, lastDate: string) {
  const ym = Temporal.PlainYearMonth.from(month)
  const from = ym.toPlainDate({ day: 1 }).subtract({ days: 1 }).toString()
  const to = ym.toPlainDate({ day: ym.daysInMonth }).add({ days: 1 }).toString()
  const range = {
    from: from < firstDate ? firstDate : from,
    to: to > lastDate ? lastDate : to,
  }
  return range.from > range.to ? null : range
}

/** First day of the week where the browser's user lives (Monday when unknown). */
export function firstDayOfWeek(language = navigator.language): number {
  try {
    const locale = new Intl.Locale(language) as Intl.Locale & {
      getWeekInfo?: () => { firstDay: number }
      weekInfo?: { firstDay: number }
    }
    return (locale.getWeekInfo?.() ?? locale.weekInfo)?.firstDay ?? 1
  } catch {
    return 1
  }
}

const stamp = (iso: string) => iso.replace(/[-:]/g, '').replace(/\.\d+/, '').replace('+0000', 'Z')
const escapeText = (text: string) =>
  text.replace(/\\/g, '\\\\').replace(/[,;]/g, '\\$&').replace(/\r?\n/g, '\\n')

/** RFC 5545 folding: lines of at most 75 octets. */
function fold(line: string): string {
  const parts: string[] = []
  let current = ''
  let size = 0
  for (const char of line) {
    const bytes = new TextEncoder().encode(char).length
    if (size + bytes > 74) {
      parts.push(current)
      current = ''
      size = 0
    }
    current += char
    size += bytes
  }
  return [...parts, current].join('\r\n ')
}

/** The appointment as an .ics file for the guest's own calendar; names no product (customers' own brands). */
export function appointmentIcs(
  event: { title: string; location: string | null; start: string; end: string; url?: string },
  now = new Date(),
): string {
  const utc = (value: string) => stamp(new Date(value).toISOString())
  return [
    'BEGIN:VCALENDAR',
    'VERSION:2.0',
    'PRODID:-//Booking//Appointment//EN',
    'BEGIN:VEVENT',
    `UID:${utc(event.start)}-${crypto.randomUUID()}`,
    `DTSTAMP:${stamp(now.toISOString())}`,
    `DTSTART:${utc(event.start)}`,
    `DTEND:${utc(event.end)}`,
    `SUMMARY:${escapeText(event.title)}`,
    ...(event.location ? [`LOCATION:${escapeText(event.location)}`] : []),
    ...(event.url ? [`DESCRIPTION:${escapeText(event.url)}`] : []),
    'END:VEVENT',
    'END:VCALENDAR',
    '',
  ]
    .map(fold)
    .join('\r\n')
}
