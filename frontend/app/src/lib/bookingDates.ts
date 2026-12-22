import type { Locale } from '@/i18n'

/** Repetitions offered when a host adds a date; everything else is set in the calendar. */
export const repeats = ['none', 'weekly', 'biweekly', 'monthly'] as const
export type Repeat = (typeof repeats)[number]

const rules: Record<Exclude<Repeat, 'none'>, string> = {
  weekly: 'FREQ=WEEKLY',
  biweekly: 'FREQ=WEEKLY;INTERVAL=2',
  monthly: 'FREQ=MONTHLY',
}

/** The rule of a new series; without a number of dates it has no end. */
export const repeatRule = (repeat: Repeat, count: number | null) =>
  repeat === 'none' ? null : rules[repeat] + (count ? `;COUNT=${count}` : '')

/** "Monday, 2 March 2099, 18:00 – 20:00"; the end with its day when it is another one. The app passes the user's `useClock()`; guests have none. */
export const dateRange = (
  date: { start: string; end: string },
  locale: Locale | string,
  timeZone: string,
  clock: Intl.DateTimeFormatOptions = {},
) =>
  new Intl.DateTimeFormat(locale, {
    weekday: 'long',
    day: 'numeric',
    month: 'long',
    year: 'numeric',
    hour: 'numeric',
    minute: '2-digit',
    timeZone,
    ...clock,
  }).formatRange(new Date(date.start), new Date(date.end))
