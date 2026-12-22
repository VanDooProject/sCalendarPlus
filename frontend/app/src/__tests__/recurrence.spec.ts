import { describe, expect, it } from 'vitest'
import type { EventResponse } from '@scalenderplus/api-client'
import { mockRuleDates, mockSeries } from '@scalenderplus/api-client/mocks'
import { createAppI18n, type Locale } from '@/i18n'
import {
  eventValues,
  toCreateRequest,
  toMergePatch,
  toSeriesPatch,
  toSplitRequest,
} from '@/lib/eventForm'
import {
  alignTo,
  applyPreset,
  countBefore,
  endBefore,
  firstDate,
  monthlyModes,
  noRecurrence,
  parseRecurrence,
  presetOf,
  recurrenceErrors,
  toRRule,
  withSeriesDates,
  type RecurrenceValues,
} from '@/lib/recurrence'
import { describeRule } from '@/lib/recurrenceText'

const translate = (locale: Locale) =>
  createAppI18n(locale).global.t as (key: string, named?: Record<string, unknown>) => string
const zone = 'Europe/Berlin'
/** Tuesday, the second one and the 10th. */
const tuesday = '2026-11-10'
const parse = (rrule: string, date = tuesday) =>
  parseRecurrence(rrule, { anchor: date, startDate: date, startTime: '18:00', timeZone: zone })

/** An occurrence of {@link mockSeries} (18:00–19:30 Berlin, winter time) with its series' rule. */
function occurrence(date: string, rrule: string, more: Partial<EventResponse> = {}): EventResponse {
  return {
    ...mockSeries,
    recurrence: { rrule },
    recurrenceId: `${date}T17:00:00Z`,
    start: { dateTime: `${date}T18:00:00`, timeZone: zone, utc: `${date}T17:00:00Z` },
    end: { dateTime: `${date}T19:30:00`, timeZone: zone, utc: `${date}T18:30:00Z` },
    ...more,
  }
}
const series = (date: string, rrule: string, more: Partial<EventResponse> = {}) => ({
  ...occurrence(date, rrule, more),
  recurrenceId: undefined,
})

describe('recurrence editor values', () => {
  it('builds the presets from the start date', () => {
    const rule = (preset: Parameters<typeof applyPreset>[1]) =>
      toRRule(applyPreset(noRecurrence(tuesday), preset), tuesday)
    expect(rule('none')).toBe('')
    expect(rule('daily')).toBe('FREQ=DAILY')
    expect(rule('weekly')).toBe('FREQ=WEEKLY;BYDAY=TU')
    expect(rule('weekdays')).toBe('FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR')
    expect(rule('monthly')).toBe('FREQ=MONTHLY;BYMONTHDAY=10')
    expect(rule('yearly')).toBe('FREQ=YEARLY')
  })

  it.each([
    'FREQ=DAILY;INTERVAL=3;COUNT=5',
    'FREQ=WEEKLY;INTERVAL=2;BYDAY=TU,TH;WKST=SU',
    'FREQ=MONTHLY;UNTIL=20270630;BYDAY=2TU',
    'FREQ=MONTHLY;BYMONTHDAY=10',
    'FREQ=YEARLY;INTERVAL=4',
  ])('reads and writes %s', (rrule) => {
    expect(toRRule(parse(rrule), tuesday)).toBe(rrule)
  })

  it('reads the last weekday and the last day of a month', () => {
    expect(parse('FREQ=MONTHLY;BYDAY=-1MO', '2026-11-30').monthly).toBe('last')
    expect(parse('FREQ=MONTHLY;BYMONTHDAY=-1', '2026-11-30').monthly).toBe('lastDay')
    expect(monthlyModes('2026-11-30')).toEqual(['day', 'last', 'lastDay'])
    expect(monthlyModes('2026-11-24')).toEqual(['day', 'nth', 'last'])
  })

  it.each([
    'FREQ=MONTHLY;BYDAY=MO,TU;BYSETPOS=-1',
    'FREQ=MONTHLY;BYMONTHDAY=1,15',
    'FREQ=YEARLY;BYMONTH=1,7',
    'FREQ=DAILY;BYDAY=MO',
    'FREQ=WEEKLY;BYDAY=FR', // The start is not one of its days.
  ])('keeps %s as it is', (rrule) => {
    const r = parse(rrule)
    expect(presetOf(r)).toBe('raw')
    expect(toRRule(r, '2026-12-24')).toBe(rrule)
  })

  it('reads UNTIL as the last date in the event zone', () => {
    // End of 31 December in Berlin.
    expect(parse('FREQ=DAILY;UNTIL=20261231T225959Z').until).toBe('2026-12-31')
    // A split series ends a second before the next occurrence (18:00): the day before.
    expect(parse('FREQ=DAILY;UNTIL=20261231T165959Z').until).toBe('2026-12-30')
  })

  it('moves the start weekday and the monthly mode with the start date', () => {
    const weekly = parse('FREQ=WEEKLY;BYDAY=TU,TH')
    expect(alignTo(weekly, '2026-11-11').weekdays).toEqual(['WE', 'TH'])
    expect(alignTo(weekly, '').weekdays).toEqual(['TU', 'TH'])
    const nth = parse('FREQ=MONTHLY;BYDAY=2TU')
    expect(toRRule(nth, '2026-11-18')).toBe('FREQ=MONTHLY;BYDAY=3WE')
    // There is no fifth Monday in most months.
    expect(toRRule(nth, '2026-11-30')).toBe('FREQ=MONTHLY;BYDAY=-1MO')
  })

  it('validates numbers and the end date', () => {
    const r: RecurrenceValues = { ...parse('FREQ=DAILY'), interval: '0', end: 'count', count: 'x' }
    expect(recurrenceErrors(r, tuesday)).toEqual({ interval: true, count: true })
    const until: RecurrenceValues = { ...r, interval: '1', end: 'until', until: '2026-11-09' }
    expect(recurrenceErrors(until, tuesday)).toEqual({ until: true })
    expect(recurrenceErrors({ ...until, until: tuesday }, tuesday)).toEqual({})
  })

  it('counts like the expansion of the rule', () => {
    for (const [rrule, start] of [
      ['FREQ=DAILY;INTERVAL=3', '2026-11-10'],
      ['FREQ=WEEKLY;INTERVAL=2;BYDAY=TU,SU', '2026-11-10'],
      ['FREQ=WEEKLY;INTERVAL=2;BYDAY=TU,SU;WKST=SU', '2026-11-10'],
      ['FREQ=MONTHLY;INTERVAL=2;BYMONTHDAY=31', '2026-08-31'],
      ['FREQ=MONTHLY;BYDAY=-1MO', '2026-11-30'],
      ['FREQ=YEARLY', '2026-11-10'],
    ] as const) {
      const dates = mockRuleDates(rrule, start)
      dates.slice(0, 20).forEach((date, i) => {
        expect(countBefore(parse(rrule, start), start, date), `${rrule} ${date}`).toBe(i)
      })
    }
  })

  it('starts a changed series on a date of its rule', () => {
    const weekly = parse('FREQ=WEEKLY;BYDAY=WE,FR', '2026-11-11')
    expect(firstDate(weekly, '2026-11-09', '2026-11-09')).toBe('2026-11-11')
    expect(firstDate(weekly, '2026-11-11', '2026-11-12')).toBe('2026-11-11')
    const secondWednesday = parse('FREQ=MONTHLY;BYDAY=2WE', '2026-11-11')
    // 2nd Tuesday 14 July + 1 day is the third Wednesday.
    expect(firstDate(secondWednesday, '2026-07-14', '2026-07-15')).toBe('2026-07-08')
  })
})

describe('recurrence in requests', () => {
  it('creates a series, starts and stops repeating', () => {
    const single = eventValues({ ...mockSeries, recurrence: undefined }, zone)
    const repeating = { ...single, recurrence: applyPreset(single.recurrence, 'weekly') }
    expect(toCreateRequest(repeating).recurrence).toEqual({ rrule: 'FREQ=WEEKLY;BYDAY=TU' })
    expect(toCreateRequest(single)).not.toHaveProperty('recurrence')
    expect(toMergePatch(single, repeating)).toEqual({
      recurrence: { rrule: 'FREQ=WEEKLY;BYDAY=TU' },
    })
    expect(toMergePatch(repeating, single)).toEqual({ recurrence: null })
  })

  it('leaves the rule out when only other fields or the time change', () => {
    const rrule = 'FREQ=WEEKLY;COUNT=8;BYDAY=TU,TH'
    const before = eventValues(occurrence('2026-11-12', rrule), zone)
    const after = { ...before, title: 'New', startTime: '17:00' }
    expect(toSeriesPatch(series('2026-11-10', rrule), before, after)).toEqual({
      title: 'New',
      start: { dateTime: '2026-11-10T17:00:00', timeZone: zone },
      end: { dateTime: '2026-11-10T19:30:00', timeZone: zone },
    })
  })

  it('"all": moving one weekday of several keeps the start of the series', () => {
    const rrule = 'FREQ=WEEKLY;BYDAY=MO,WE,FR'
    const before = eventValues(occurrence('2026-11-18', rrule), zone)
    const after = { ...before, startDate: '2026-11-19', endDate: '2026-11-19' }
    expect(toSeriesPatch(series('2026-11-09', rrule), before, after)).toEqual({
      start: { dateTime: '2026-11-09T18:00:00', timeZone: zone },
      end: { dateTime: '2026-11-09T19:30:00', timeZone: zone },
      recurrence: { rrule: 'FREQ=WEEKLY;BYDAY=MO,TH,FR' },
    })
  })

  it('"all": removing the first weekday starts on the next one', () => {
    const rrule = 'FREQ=WEEKLY;BYDAY=MO,WE'
    const before = eventValues(occurrence('2026-11-18', rrule), zone)
    const after = {
      ...before,
      recurrence: { ...before.recurrence, weekdays: ['WE' as const] },
    }
    expect(toSeriesPatch(series('2026-11-09', rrule), before, after)).toEqual({
      start: { dateTime: '2026-11-11T18:00:00', timeZone: zone },
      end: { dateTime: '2026-11-11T19:30:00', timeZone: zone },
      recurrence: { rrule: 'FREQ=WEEKLY;BYDAY=WE' },
    })
  })

  it('"this and following": an unchanged number of times stays the total', () => {
    const rrule = 'FREQ=WEEKLY;COUNT=12;BYDAY=TU'
    const event = occurrence('2026-11-17', rrule)
    const master = series('2026-11-03', rrule)
    const before = eventValues(event, zone)
    const moved = { ...before, startDate: '2026-11-18', endDate: '2026-11-18' }
    expect(toSplitRequest(event, master, before, moved)).toMatchObject({
      recurrenceId: '2026-11-17T17:00:00Z',
      recurrence: { rrule: 'FREQ=WEEKLY;COUNT=10;BYDAY=WE' },
    })
    const count = { ...before, recurrence: { ...before.recurrence, count: '4' } }
    expect(toSplitRequest(event, master, before, count).recurrence).toEqual({
      rrule: 'FREQ=WEEKLY;COUNT=4;BYDAY=TU',
    })
    expect(toSplitRequest(event, master, before, { ...before, title: 'New' })).toEqual({
      recurrenceId: '2026-11-17T17:00:00Z',
      title: 'New',
    })
  })

  it('"this and following" from a moved occurrence keeps to the days of the rule', () => {
    const rrule = 'FREQ=WEEKLY;BYDAY=TU'
    const event = occurrence('2026-11-17', rrule, {
      modified: true,
      start: { dateTime: '2026-11-19T20:00:00', timeZone: zone, utc: '2026-11-19T19:00:00Z' },
      end: { dateTime: '2026-11-19T21:00:00', timeZone: zone, utc: '2026-11-19T20:00:00Z' },
    })
    const before = eventValues(event, zone)
    expect(presetOf(before.recurrence)).toBe('weekly')
    const after = { ...before, startDate: '2026-11-20', endDate: '2026-11-20' }
    expect(toSplitRequest(event, series('2026-11-03', rrule), before, after)).toMatchObject({
      start: { dateTime: '2026-11-18T18:00:00' },
      recurrence: { rrule: 'FREQ=WEEKLY;BYDAY=WE' },
    })
  })

  it('keeps extra and excluded dates when the rule is replaced', () => {
    const source = {
      rrule: 'FREQ=WEEKLY',
      rdates: ['2026-11-12T18:00:00'],
      exdates: ['2026-11-17T18:00:00'],
    }
    expect(
      withSeriesDates('FREQ=DAILY', source, '2026-11-10T18:00:00', '2026-11-11T19:00:00'),
    ).toEqual({
      rrule: 'FREQ=DAILY',
      rdates: ['2026-11-13T19:00:00'],
      exdates: ['2026-11-18T19:00:00'],
    })
    expect(withSeriesDates('FREQ=DAILY', source, '2026-11-10T18:00:00', '2026-11-10')).toEqual({
      rrule: 'FREQ=DAILY',
      rdates: ['2026-11-12'],
      exdates: ['2026-11-17'],
    })
    expect(
      withSeriesDates('FREQ=DAILY', source, '2026-11-17T18:00:00', '2026-11-17T18:00:00'),
    ).toEqual({ rrule: 'FREQ=DAILY', exdates: ['2026-11-17T18:00:00'] })
  })

  it('ends a series before an occurrence', () => {
    const source = { rrule: 'FREQ=WEEKLY;COUNT=8;BYDAY=TU', rdates: ['2026-12-24T18:00:00'] }
    expect(
      endBefore(source, { recurrenceId: '2026-11-17T17:00:00Z', start: '2026-11-17T18:00:00' }),
    ).toEqual({ rrule: 'FREQ=WEEKLY;BYDAY=TU;UNTIL=20261117T165959Z', rdates: [], exdates: [] })
    expect(
      endBefore({ rrule: 'FREQ=DAILY' }, { recurrenceId: '2026-11-17', start: '2026-11-17' }).rrule,
    ).toBe('FREQ=DAILY;UNTIL=20261116')
  })
})

describe('describing rules', () => {
  it.each([
    ['FREQ=WEEKLY;COUNT=8', 'Weekly, 8 times', 'Wöchentlich, 8-mal'],
    ['FREQ=WEEKLY;BYDAY=TU', 'Weekly on Tuesday', 'Wöchentlich am Dienstag'],
    ['FREQ=WEEKLY;BYDAY=TU,TH', 'Weekly on Tue, Thu', 'Wöchentlich am Di, Do'],
    ['FREQ=MONTHLY;BYMONTHDAY=10', 'Monthly on day 10', 'Monatlich am 10.'],
    ['FREQ=MONTHLY;BYDAY=2TU', 'Monthly on the second Tuesday', 'Monatlich am zweiten Dienstag'],
    ['FREQ=MONTHLY;BYDAY=-1MO', 'Monthly on the last Monday', 'Monatlich am letzten Montag'],
    ['FREQ=MONTHLY;BYDAY=MO;BYSETPOS=1', 'Monthly', 'Monatlich'],
    [
      'RRULE:FREQ=DAILY;INTERVAL=2;UNTIL=20261231',
      'Every 2 days, until Dec 31, 2026',
      'Alle 2 Tage, bis 31.12.2026',
    ],
    ['FREQ=HOURLY', 'FREQ=HOURLY', 'FREQ=HOURLY'],
  ])('%s', (rrule, en, de) => {
    expect(describeRule(translate('en'), rrule, { locale: 'en' })).toBe(en)
    expect(describeRule(translate('de'), rrule, { locale: 'de' })).toBe(de)
  })
})
