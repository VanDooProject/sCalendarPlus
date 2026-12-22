import { ruleParts, untilDate, weekdayCodes } from './recurrence'

type Translate = (key: string, named?: Record<string, unknown>) => string

export interface DescribeOptions {
  locale?: string
  /** Zone and start time (`HH:MM`) of a timed series, to read `UNTIL` as a date. */
  timeZone?: string | null
  startTime?: string
}

/** Weekday name of an iCalendar code (`TU`). */
export function weekdayName(
  code: string,
  locale: string,
  style: 'long' | 'short' | 'narrow' = 'long',
): string {
  // 2024-01-01 was a Monday.
  const date = new Date(Date.UTC(2024, 0, 1 + weekdayCodes.findIndex((c) => c === code)))
  return new Intl.DateTimeFormat(locale, { weekday: style, timeZone: 'UTC' }).format(date)
}

/** A calendar date (`YYYY-MM-DD`) in words. */
export function formatDate(date: string, locale: string, options?: Intl.DateTimeFormatOptions) {
  return new Intl.DateTimeFormat(locale, {
    ...(options ?? { dateStyle: 'medium' }),
    timeZone: 'UTC',
  }).format(new Date(`${date}T00:00:00Z`))
}

const nth: Record<string, string> = {
  '1': 'first',
  '2': 'second',
  '3': 'third',
  '4': 'fourth',
  '-1': 'last',
}

/**
 * A short description of an RRULE ("Weekly on Tuesday, 8 times"). Parts it does not describe are
 * left out; an unknown frequency shows the rule itself.
 */
export function describeRule(t: Translate, rrule: string, options: DescribeOptions = {}): string {
  const locale = options.locale ?? 'en'
  const parts = ruleParts(rrule)
  const freq = (parts.FREQ ?? '').toLowerCase()
  if (!['daily', 'weekly', 'monthly', 'yearly'].includes(freq)) return rrule
  const interval = Number(parts.INTERVAL ?? '1')
  let rule = interval > 1 ? t(`event.rule.every.${freq}`, { n: interval }) : t(`event.rule.${freq}`)

  const days = parts.BYDAY?.split(',') ?? []
  const ordinal = /^([+-]?\d+)([A-Z]{2})$/.exec(days[0] ?? '')
  if (parts.BYSETPOS || parts.BYMONTH) {
    // Not described in words.
  } else if (freq === 'weekly' && days.join() === 'MO,TU,WE,TH,FR' && interval === 1) {
    rule = t('event.rule.weekdays')
  } else if (freq === 'weekly' && days.length) {
    const names = days.map((d) => weekdayName(d, locale, days.length > 1 ? 'short' : 'long'))
    rule = t('event.rule.onDays', { rule, days: names.join(', ') })
  } else if (freq === 'monthly' && days.length === 1 && ordinal && nth[Number(ordinal[1])]) {
    rule = t('event.rule.onNth', {
      rule,
      nth: t(`event.rule.nth.${nth[Number(ordinal[1])]}`),
      day: weekdayName(ordinal[2]!, locale),
    })
  } else if (freq === 'monthly' && !days.length && parts.BYMONTHDAY === '-1') {
    rule = t('event.rule.onLastDay', { rule })
  } else if (freq === 'monthly' && !days.length && /^\d+$/.test(parts.BYMONTHDAY ?? '')) {
    rule = t('event.rule.onDay', { rule, day: parts.BYMONTHDAY })
  }

  if (parts.COUNT === '1') return t('event.rule.once', { rule })
  if (parts.COUNT) return t('event.rule.count', { rule, n: Number(parts.COUNT) })
  if (parts.UNTIL) {
    const date = untilDate(parts.UNTIL, options.timeZone, options.startTime)
    return t('event.rule.until', { rule, date: formatDate(date, locale) })
  }
  return rule
}
