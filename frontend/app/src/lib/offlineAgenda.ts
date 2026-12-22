import { Temporal } from 'temporal-polyfill'
import type { MappedEvent } from './calendarView'

/**
 * The agenda of the next 14 days, kept on this device to be read without a connection. Stored only
 * after a login with "Keep me signed in": on a shared computer nothing outlives the session.
 * `localStorage`, because deleting is immediate there and holds for every open tab.
 */
export const offlineDays = 14

const allowedKey = 'scal.offline.allowed'
const agendaKey = 'scal.offline.agenda'

/** What the offline agenda shows of an event (no description, no ids of people or calendars). */
export interface OfflineEvent {
  id: string
  /** Empty for a busy block without a cover title. */
  title: string
  busy: boolean
  /** Dates (all-day, exclusive end) or instants. */
  start: string
  end: string
  allDay: boolean
  color: string
  location: string | null
}

export interface OfflineAgenda {
  version: 1
  savedAt: string
  timeZone: string
  /** The profile's clock; missing in agendas stored by an older version. */
  timeFormat?: string
  /** First day and the day after the last one. */
  from: string
  to: string
  events: OfflineEvent[]
}

export function offlineAllowed(): boolean {
  try {
    return localStorage.getItem(allowedKey) === '1'
  } catch {
    return false
  }
}

/** Deletes the agenda; nothing is stored again before the next login that allows it. */
export function forgetOfflineAgenda(): void {
  try {
    localStorage.removeItem(allowedKey)
    localStorage.removeItem(agendaKey)
  } catch {
    // Storage blocked: nothing was stored either.
  }
}

/** Called by every login: also removes what an earlier user of this browser left. */
export function startOfflineAgenda(allowed: boolean): void {
  forgetOfflineAgenda()
  if (!allowed) return
  try {
    localStorage.setItem(allowedKey, '1')
  } catch {
    // Storage blocked: no offline agenda.
  }
}

export function toOfflineEvent(event: MappedEvent): OfflineEvent {
  const { busy, source } = event.extendedProps
  return {
    id: event.id,
    title: event.title,
    busy,
    start: event.start,
    end: event.end,
    allDay: event.allDay,
    color: event.color,
    location: busy ? null : (source.location ?? null),
  }
}

/** A request that ends after the sign-out finds the permission gone and stores nothing. */
export function saveOfflineAgenda(agenda: OfflineAgenda): void {
  if (!offlineAllowed()) return
  try {
    localStorage.setItem(agendaKey, JSON.stringify(agenda))
  } catch {
    // Over the quota: an old agenda would be wrong without saying so.
    localStorage.removeItem(agendaKey)
  }
}

/** The stored agenda, or null when there is none or all of its days are over (it is deleted then). */
export function readOfflineAgenda(now = Temporal.Now.instant()): OfflineAgenda | null {
  try {
    if (!offlineAllowed()) return null
    const agenda = JSON.parse(localStorage.getItem(agendaKey) ?? 'null') as OfflineAgenda | null
    if (agenda?.version !== 1) return null
    const today = now.toZonedDateTimeISO(agenda.timeZone).toPlainDate()
    if (Temporal.PlainDate.compare(today, agenda.to) >= 0) {
      localStorage.removeItem(agendaKey)
      return null
    }
    return agenda
  } catch {
    return null
  }
}

export interface OfflineDay {
  date: string
  events: OfflineEvent[]
}

/** The stored days from today on, each with the events that touch it (all-day ones first). */
export function offlineAgendaDays(
  agenda: OfflineAgenda,
  now = Temporal.Now.instant(),
): OfflineDay[] {
  const today = now.toZonedDateTimeISO(agenda.timeZone).toPlainDate()
  const first = Temporal.PlainDate.from(agenda.from)
  let day = Temporal.PlainDate.compare(today, first) > 0 ? today : first
  const days: OfflineDay[] = []
  for (; Temporal.PlainDate.compare(day, agenda.to) < 0; day = day.add({ days: 1 })) {
    const date = day.toString()
    const next = day.add({ days: 1 })
    const from = day.toZonedDateTime(agenda.timeZone).epochMilliseconds
    const to = next.toZonedDateTime(agenda.timeZone).epochMilliseconds
    days.push({
      date,
      events: agenda.events
        .filter((e) =>
          e.allDay
            ? e.start < next.toString() && e.end > date
            : Date.parse(e.start) < to &&
              // An event without duration belongs to the day it starts on.
              (Date.parse(e.end) > from || Date.parse(e.start) >= from),
        )
        .sort((a, b) => Number(b.allDay) - Number(a.allDay) || a.start.localeCompare(b.start)),
    })
  }
  return days
}
