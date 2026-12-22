/** The clock of the profile: `auto` follows the UI language (English 12 hours, German 24 hours). */
export const timeFormats = ['auto', '12h', '24h'] as const
export type TimeFormat = (typeof timeFormats)[number]

/** `Intl.DateTimeFormat` options of the chosen clock; spread them after the other options. */
export interface ClockOptions {
  hourCycle?: 'h12' | 'h23'
}

export function clockOptions(timeFormat: string | null | undefined): ClockOptions {
  if (timeFormat === '12h') return { hourCycle: 'h12' }
  if (timeFormat === '24h') return { hourCycle: 'h23' }
  return {}
}

/** A wall time (`HH:mm`) as text, e.g. `14:30` or `2:30 PM`. */
export function formatWallTime(time: string, locale: string, clock: ClockOptions): string {
  return new Intl.DateTimeFormat(locale, {
    hour: clock.hourCycle === 'h23' ? '2-digit' : 'numeric',
    minute: '2-digit',
    timeZone: 'UTC',
    ...clock,
  }).format(new Date(`2026-01-01T${time}:00Z`))
}

/** A typed time as `HH:mm`, or null: `14:30`, `1430`, `14.30`, `9`, `2:30 pm`, `2p`. */
export function parseWallTime(text: string): string | null {
  const match = /^(\d{1,2})(?:[:.]?(\d{2}))?\s*(?:([ap])\.?(?:m\.?)?)?$/i.exec(text.trim())
  if (!match) return null
  let hour = Number(match[1])
  const minute = Number(match[2] ?? 0)
  const half = match[3]?.toLowerCase()
  if (half) {
    if (hour < 1 || hour > 12) return null
    hour = (hour % 12) + (half === 'p' ? 12 : 0)
  }
  if (hour > 23 || minute > 59) return null
  return `${String(hour).padStart(2, '0')}:${String(minute).padStart(2, '0')}`
}
