import { describe, expect, it } from 'vitest'
import { mockBookingPage } from '@scalenderplus/api-client/mocks'
import type { BookingFieldEntry } from '@scalenderplus/api-client'
import { answersBody, apiAnswerErrors, emptyAnswers, validateAnswers } from '@/lib/bookingAnswers'
import {
  embedSnippet,
  fieldKey,
  fromResponse,
  newField,
  newPage,
  toRequest,
  validatePage,
} from '@/lib/bookingPage'
import { addMonths, appointmentIcs, monthRange, monthWeeks, slotsByDate } from '@/lib/bookingSlots'

const field = (type: string, extra: Partial<BookingFieldEntry> = {}): BookingFieldEntry => ({
  key: 'f',
  type,
  label: 'F',
  required: false,
  ...extra,
})

describe('answers of a booking form', () => {
  it.each([
    ['email', 'mia@example.com', null, undefined],
    ['email', 'mia@example', null, 'email'],
    ['phone', '+43 1 5136100', null, undefined],
    ['phone', '01 5136100', 'AT', undefined],
    ['phone', '01 5136100', null, 'phoneCountry'],
    ['phone', 'call me', 'AT', 'phone'],
    ['url', 'https://example.com', null, undefined],
    ['url', 'javascript:alert(1)', null, 'url'],
    ['number', '2,5', null, undefined],
    ['number', 'two', null, 'number'],
  ])('checks %s "%s" (default country %s): %s', (type, value, country, error) => {
    expect(validateAnswers('Mia', [field(type)], { f: value }, country)['answers.f']?.key).toBe(
      error,
    )
  })

  it('checks length, range and required answers', () => {
    const text = field('text', { minLength: 3, maxLength: 5 })
    const keyOf = (f: BookingFieldEntry, value: string | boolean) =>
      validateAnswers('Mia', [f], { f: value }, null)['answers.f']?.key
    expect(keyOf(text, 'ab')).toBe('minLength')
    expect(keyOf(text, 'abcdef')).toBe('maxLength')
    expect(keyOf(text, '')).toBeUndefined()
    expect(keyOf(field('number', { min: 1, max: 8 }), '9')).toBe('max')
    expect(keyOf(field('text', { required: true }), '  ')).toBe('required')
    expect(keyOf(field('checkbox', { required: true }), false)).toBe('consent')
    expect(validateAnswers(' ', [], {}, null).name?.key).toBe('required')
  })

  it('asks for a complete address only when it is required or begun', () => {
    const address = field('address')
    const billing = field('billing_address', { required: true })
    const empty = emptyAnswers([address], 'AT')
    expect(validateAnswers('Mia', [address], empty, 'AT')).toEqual({})
    expect(answersBody([address], empty)).toEqual({})
    expect(
      Object.keys(validateAnswers('Mia', [billing], emptyAnswers([billing], null), null)).sort(),
    ).toEqual(['answers.f.city', 'answers.f.country', 'answers.f.name', 'answers.f.street'])

    const begun = { f: { ...(empty.f as object), street: ' Ring 1 ', company: 'x' } as never }
    expect(Object.keys(validateAnswers('Mia', [address], begun, 'AT'))).toEqual(['answers.f.city'])
    expect(answersBody([address], begun)).toEqual({ f: { street: 'Ring 1', country: 'AT' } })
  })

  it("maps the api's field errors to our messages", () => {
    const fields = [field('phone', { key: 'tel' }), field('billing_address', { key: 'bill' })]
    expect(
      apiAnswerErrors(
        { 'answers.tel': ['x'], 'answers.bill.vatId': ['x'], 'answers.gone': ['x'], start: ['x'] },
        fields,
      ),
    ).toEqual({ 'answers.tel': { key: 'phone' }, 'answers.bill.vatId': { key: 'vatId' } })
  })
})

describe('free times', () => {
  const slot = (start: string) => ({ start, end: start })

  it("groups by the guest's date", () => {
    const slots = [slot('2026-11-02T08:00:00+00:00'), slot('2026-11-02T23:30:00+00:00')]
    expect([...slotsByDate(slots, 'UTC').keys()]).toEqual(['2026-11-02'])
    expect([...slotsByDate(slots, 'Asia/Tokyo').keys()]).toEqual(['2026-11-02', '2026-11-03'])
  })

  it('lays out months and clips the query to what can be booked', () => {
    expect(addMonths('2026-12', 1)).toBe('2027-01')
    const weeks = monthWeeks('2026-11') // starts on a Sunday
    expect(weeks[0]).toEqual([null, null, null, null, null, null, '2026-11-01'])
    expect(monthWeeks('2026-11', 7)[0]![0]).toBe('2026-11-01')
    expect(weeks.flat().filter(Boolean)).toHaveLength(30)
    expect(monthRange('2026-11', '2026-11-10', '2027-01-09')).toEqual({
      from: '2026-11-10',
      to: '2026-12-01',
    })
    expect(monthRange('2027-03', '2026-11-10', '2027-01-09')).toBeNull()
  })

  it('writes an .ics file with escaped and folded lines', () => {
    const ics = appointmentIcs({
      title: 'Call; with, comma',
      location: 'Ü'.repeat(60),
      start: '2026-11-02T08:00:00+00:00',
      end: '2026-11-02T09:00:00+00:00',
    })
    expect(ics).toContain('DTSTART:20261102T080000Z\r\n')
    expect(ics).toContain('SUMMARY:Call\\; with\\, comma\r\n')
    for (const line of ics.split('\r\n'))
      expect(new TextEncoder().encode(line).length).toBeLessThanOrEqual(75)
  })
})

describe('settings of a booking page', () => {
  it('sends back what it loaded', () => {
    const { ...sent } = toRequest(fromResponse(mockBookingPage)) as Record<string, unknown>
    for (const [key, value] of Object.entries(sent)) {
      if (key === 'fields') continue
      expect([key, value]).toEqual([key, mockBookingPage[key as keyof typeof mockBookingPage]])
    }
    expect(toRequest(fromResponse(mockBookingPage)).fields).toMatchObject(
      mockBookingPage.fields.map(({ key, type, label }) => ({ key, type, label })),
    )
  })

  it('makes readable, unique field keys', () => {
    expect(fieldKey('Straße & Nr.', [])).toBe('strasse_nr')
    expect(fieldKey('Größe', ['grosse'])).toBe('grosse_2')
    expect(fieldKey('123', [])).toBe('field')
    expect(fieldKey('名前', [])).toBe('field')
    expect(fieldKey('x'.repeat(80), [])).toHaveLength(34)
  })

  it('checks numbers, hours, dates and options', () => {
    const draft = newPage('c', 'UTC', 'Email', 'AT')
    draft.title = 'Call'
    expect(validatePage(draft)).toEqual({})

    draft.bufferBefore = '-5'
    draft.duration = '2'
    draft.weekly.monday = [{ start: '12:00', end: '09:00' }]
    draft.dates = [
      { date: '2026-12-24', ranges: [] },
      { date: '2026-12-24', ranges: [] },
    ]
    const select = { ...newField('select', 'Kind'), options: 'a\na' }
    draft.fields.push(select)
    expect(
      Object.fromEntries(Object.entries(validatePage(draft)).map(([k, v]) => [k, v.key])),
    ).toEqual({
      bufferBefore: 'range',
      duration: 'range',
      'weekly.monday': 'hours',
      'dates.1': 'duplicateDate',
      [`fields.${select.id}.options`]: 'options',
    })
  })

  it('escapes the title in the embed code', () => {
    expect(embedSnippet({ ...mockBookingPage, title: '"><script>' })).toContain(
      'data-title="&quot;>&lt;script>"',
    )
  })
})
