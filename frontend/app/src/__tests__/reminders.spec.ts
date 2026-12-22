import { describe, expect, it } from 'vitest'
import { createI18n } from 'vue-i18n'
import { allDayPresets, describeReminder, timedPresets } from '@/lib/reminders'
import de from '@/locales/de.json'
import en from '@/locales/en.json'

const i18n = createI18n({ legacy: false, locale: 'en', messages: { en, de } })
const t = i18n.global.t as unknown as Parameters<typeof describeReminder>[0]

describe('describeReminder', () => {
  it('uses the largest whole unit for timed events', () => {
    expect(timedPresets.map((m) => describeReminder(t, 'en-GB', m, false))).toEqual([
      'When it starts',
      '5 minutes before',
      '10 minutes before',
      '15 minutes before',
      '30 minutes before',
      '1 hour before',
      '2 hours before',
      '1 day before',
      '2 days before',
      '1 week before',
    ])
    expect(describeReminder(t, 'en-GB', 90, false)).toBe('90 minutes before')
  })

  it('names day and time for all-day events', () => {
    expect(allDayPresets.map((m) => describeReminder(t, 'en-GB', m, true))).toEqual([
      'On the day at 9:00',
      'The day before at 9:00',
      '2 days before at 9:00',
      '7 days before at 9:00',
    ])
    expect(describeReminder(t, 'en-GB', 0, true)).toBe('On the day at 0:00')
    expect(describeReminder(t, 'en', 900, true, { hourCycle: 'h23' })).toBe(
      'The day before at 09:00',
    )
  })
})
