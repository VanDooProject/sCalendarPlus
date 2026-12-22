import { Temporal } from 'temporal-polyfill'
import type { components } from '@scalendarplus/api-client'

export type BusyBlock = components['schemas']['BusyBlockResponse']
export type AvailabilityPrincipal = components['schemas']['AvailabilityPrincipalDto']

/** The api takes at most this many people and groups per request. */
export const principalsPerRequest = 200

/** The part of a busy block within one day, with its position in percent of that day. */
export interface DaySegment {
  start: Date
  end: Date
  left: number
  width: number
}

/** Start (inclusive) and end (exclusive) of a day in a zone, in epoch ms (23 to 25 hours apart). */
export function dayBounds(day: Temporal.PlainDate, timeZone: string): { from: number; to: number } {
  return {
    from: day.toZonedDateTime(timeZone).epochMilliseconds,
    to: day.add({ days: 1 }).toZonedDateTime(timeZone).epochMilliseconds,
  }
}

/** The busy blocks that touch a day, cut to it. */
export function daySegments(
  busy: readonly BusyBlock[],
  day: Temporal.PlainDate,
  timeZone: string,
): DaySegment[] {
  const { from, to } = dayBounds(day, timeZone)
  return busy.flatMap((block) => {
    const start = Math.max(Date.parse(block.start), from)
    const end = Math.min(Date.parse(block.end), to)
    if (end <= start) return []
    return [
      {
        start: new Date(start),
        end: new Date(end),
        left: ((start - from) / (to - from)) * 100,
        width: ((end - start) / (to - from)) * 100,
      },
    ]
  })
}

/** Joins overlapping and touching blocks of several people: when at least one of them is busy. */
export function mergeBusy(lists: readonly (readonly BusyBlock[])[]): BusyBlock[] {
  const merged: { start: number; end: number }[] = []
  const all = lists
    .flat()
    .map((b) => ({ start: Date.parse(b.start), end: Date.parse(b.end) }))
    .sort((a, b) => a.start - b.start)
  for (const block of all) {
    const last = merged.at(-1)
    if (last && block.start <= last.end) last.end = Math.max(last.end, block.end)
    else merged.push({ ...block })
  }
  return merged.map((b) => ({
    start: new Date(b.start).toISOString(),
    end: new Date(b.end).toISOString(),
  }))
}
