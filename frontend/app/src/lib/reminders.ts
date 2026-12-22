import type { useI18n } from 'vue-i18n'
import type { ClockOptions } from '@/lib/timeFormat'

type Translate = ReturnType<typeof useI18n>['t']

/** The API's limit (`EventReminder.MaxPerEvent`). */
export const maxReminders = 5

const day = 1440

/** Offered choices in minutes before the start. All-day events count from midnight: 09:00 on the day, the day before, … */
export const timedPresets = [0, 5, 10, 15, 30, 60, 120, day, 2 * day, 7 * day]
export const allDayPresets = [-540, 900, 2 * day - 540, 7 * day - 540]

/** "10 minutes before", or for all-day events "The day before at 09:00". */
export function describeReminder(
  t: Translate,
  locale: string,
  minutes: number,
  allDay: boolean,
  clock: ClockOptions = {},
): string {
  if (allDay) {
    const days = Math.max(0, Math.ceil(minutes / day))
    const time = new Intl.DateTimeFormat(locale, {
      hour: 'numeric',
      minute: '2-digit',
      timeZone: 'UTC',
      ...clock,
    }).format(new Date((days * day - minutes) * 60_000))
    if (days === 0) return t('reminders.sameDay', { time })
    if (days === 1) return t('reminders.dayBefore', { time })
    return t('reminders.daysBefore', { n: days, time })
  }
  if (minutes <= 0) return t('reminders.atStart')
  for (const [unit, size] of [
    ['weeks', 7 * day],
    ['days', day],
    ['hours', 60],
  ] as const) {
    if (minutes % size === 0) return t(`reminders.${unit}`, { n: minutes / size }, minutes / size)
  }
  return t('reminders.minutes', { n: minutes }, minutes)
}
