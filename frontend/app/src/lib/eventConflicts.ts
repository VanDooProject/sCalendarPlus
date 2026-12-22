import { Temporal } from 'temporal-polyfill'
import type { CalendarResponse, EventResponse } from '@scalendarplus/api-client'
import { endBeforeStart, type EventFormValues } from './eventForm'

/** The time of the form as instants, or null while it is incomplete or its end is not after its start. */
export function formWindow(
  v: EventFormValues,
  viewerZone: string,
): { from: string; to: string } | null {
  try {
    if (endBeforeStart(v)) return null
    const instant = (z: Temporal.ZonedDateTime) =>
      z.toInstant().toString({ smallestUnit: 'second' })
    if (v.allDay) {
      return {
        from: instant(Temporal.PlainDate.from(v.startDate).toZonedDateTime(viewerZone)),
        to: instant(
          Temporal.PlainDate.from(v.endDate).add({ days: 1 }).toZonedDateTime(viewerZone),
        ),
      }
    }
    const from = Temporal.PlainDateTime.from(`${v.startDate}T${v.startTime}`)
    const to = Temporal.PlainDateTime.from(`${v.endDate}T${v.endTime}`)
    const window = {
      from: instant(from.toZonedDateTime(v.timeZone)),
      to: instant(to.toZonedDateTime(v.timeZone)),
    }
    // Both ends in a DST gap or overlap can collapse the window.
    return window.from < window.to ? window : null
  } catch {
    return null
  }
}

/** The calendars a new time can clash in: the user's own ones and the event's calendar. */
export function conflictCalendarIds(
  calendars: readonly CalendarResponse[],
  userId: string | undefined,
  targetId: string,
): string[] {
  const own = calendars
    .filter((c) => c.owner.type === 'user' && c.owner.id === userId)
    .map((c) => c.id)
  // An event shared with me lies in a calendar I can't see: the api ignores such ids.
  return [...new Set([...own, ...(targetId ? [targetId] : [])])].sort()
}

/** Events that take up the time: not the edited event (or its series), not cancelled, not "free". */
export function conflictingEvents(
  items: readonly EventResponse[],
  editedId: string | undefined,
): EventResponse[] {
  return items.filter(
    (e) => e.id !== editedId && e.transparency !== 'transparent' && e.status !== 'cancelled',
  )
}
