import type { EventResponse } from '@scalenderplus/api-client'

/** "Mon, 2 Nov · 18:00 – 20:00" in `timeZone`; all-day events as dates (their end is exclusive). `clock`: see `useClock`. */
export function formatWhen(
  event: Pick<EventResponse, 'start' | 'end' | 'allDay'>,
  timeZone: string,
  locale: string,
  clock: Pick<Intl.DateTimeFormatOptions, 'hourCycle'> = {},
): string {
  if (event.allDay && event.start.date && event.end.date) {
    const format = new Intl.DateTimeFormat(locale, {
      weekday: 'short',
      day: 'numeric',
      month: 'long',
      year: 'numeric',
      timeZone: 'UTC',
    })
    const start = new Date(`${event.start.date}T00:00:00Z`)
    const last = new Date(Date.parse(`${event.end.date}T00:00:00Z`) - 86_400_000)
    return last > start ? format.formatRange(start, last) : format.format(start)
  }
  if (!event.start.utc || !event.end.utc) return ''
  const format = new Intl.DateTimeFormat(locale, {
    weekday: 'short',
    day: 'numeric',
    month: 'long',
    hour: 'numeric',
    minute: '2-digit',
    timeZone,
    ...clock,
  })
  return format.formatRange(new Date(event.start.utc), new Date(event.end.utc))
}
