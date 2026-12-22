import { describe, expect, it } from 'vitest'
import { mockBookingPage } from '@scalenderplus/api-client/mocks'
import type { BookingFieldEntry } from '@scalenderplus/api-client'
import { answersBody, apiAnswerErrors, emptyAnswers, validateAnswers } from '@/lib/bookingAnswers'
import {
  conditionError,
  fieldKey,
  flowDepth,
  formFromResponse,
  formRequest,
  moveForm,
  newField,
  newOption,
  previewFields,
  validateForm,
  type FormDraft,
} from '@/lib/bookingForm'
import {
  embedSnippet,
  iframeSnippet,
  fromResponse,
  newPage,
  toRequest,
  validatePage,
} from '@/lib/bookingPage'
import { emptyTexts, localizePage } from '@/lib/bookingTexts'
import { addMonths, appointmentIcs, monthRange, monthWeeks, slotsByDate } from '@/lib/bookingSlots'

const field = (type: string, extra: Partial<BookingFieldEntry> = {}): BookingFieldEntry => ({
  key: 'f',
  type,
  label: 'F',
  required: false,
  hidden: false,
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

describe('patterns and VAT ids', () => {
  const code = {
    ...field('text', { pattern: 'a|[A-Z]{2}\\d', patternMessage: 'Like AB1.' }),
    key: 'k',
  }
  const errorOf = (f: BookingFieldEntry, value: string) =>
    validateAnswers('Ann', [f], { k: value }, null)['answers.k']

  it('match the whole answer and show the host’s message', () => {
    expect(errorOf(code, 'AB1')).toBeUndefined()
    expect(errorOf(code, 'ab')).toEqual({ key: 'pattern', text: 'Like AB1.' })
    expect(errorOf({ ...code, patternMessage: null }, 'ab')).toEqual({ key: 'pattern' })
    // One the browser cannot use is left to the api.
    expect(errorOf({ ...code, pattern: '(?i)a' + '(' }, 'x')).toBeUndefined()
    expect(apiAnswerErrors({ 'answers.k': ['No.'] }, [code])).toEqual({
      'answers.k': { key: 'pattern', text: 'Like AB1.' },
    })
    const vat = { ...field('vat_id'), key: 'k' }
    expect(apiAnswerErrors({ 'answers.k': ['No.'] }, [vat])).toEqual({
      'answers.k': { key: 'vatId' },
    })
  })

  it('are checked when the form is saved and dropped with another type', () => {
    const texts = { ...emptyTexts(), en: 'Code' }
    const draft = {
      ...newField('text', texts),
      pattern: '(',
      patternMessage: { en: 'Hm', de: 'Tja' },
    }
    const form = { fields: [draft], defaultCountry: '', detailsInEvent: false }
    expect(validateForm(form, 'en')[`fields.${draft.id}.pattern`]).toEqual({ key: 'pattern' })
    draft.pattern = 'a+'
    expect(formRequest(form, 'en').fields![0]).toMatchObject({
      pattern: 'a+',
      patternMessage: 'Hm',
      translations: { de: { patternMessage: 'Tja' } },
    })
    draft.type = 'email'
    expect(formRequest(form, 'en').fields![0]).toMatchObject({
      pattern: null,
      patternMessage: null,
    })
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
    expect(ics.toLowerCase()).not.toContain('scalender')
    for (const line of ics.split('\r\n'))
      expect(new TextEncoder().encode(line).length).toBeLessThanOrEqual(75)
  })
})

describe('settings of a booking page', () => {
  it('sends back what it loaded, flows and translations included', () => {
    const form = formRequest(formFromResponse(mockBookingPage), 'en')
    const { fields, ...sent } = toRequest(fromResponse(mockBookingPage), form)
    expect(mockBookingPage).toMatchObject({
      ...sent,
      translations: { de: { title: 'Erstgespräch', description: 'Lerne den Verein kennen.' } },
    })
    // Members without a value are null in one and missing in the other.
    const clean = (value: unknown) =>
      JSON.parse(JSON.stringify(value, (_, v: unknown) => v ?? undefined)) as unknown
    expect(clean(fields)).toEqual(clean(mockBookingPage.fields))
  })

  it('makes readable, unique field keys', () => {
    expect(fieldKey('Straße & Nr.', [])).toBe('strasse_nr')
    expect(fieldKey('Größe', ['grosse'])).toBe('grosse_2')
    expect(fieldKey('123', [])).toBe('field')
    expect(fieldKey('名前', [])).toBe('field')
    expect(fieldKey('x'.repeat(80), [])).toHaveLength(34)
  })

  it('checks numbers, hours and dates', () => {
    const draft = newPage('c', 'UTC', 'en')
    draft.title.en = 'Call'
    expect(validatePage(draft)).toEqual({})

    draft.bufferBefore = '-5'
    draft.duration = '2'
    draft.weekly.monday = [{ start: '12:00', end: '09:00' }]
    draft.dates = [
      { date: '2026-12-24', ranges: [] },
      { date: '2026-12-24', ranges: [] },
    ]
    expect(
      Object.fromEntries(Object.entries(validatePage(draft)).map(([k, v]) => [k, v.key])),
    ).toEqual({
      bufferBefore: 'range',
      duration: 'range',
      'weekly.monday': 'hours',
      'dates.1': 'duplicateDate',
    })
  })

  it('keeps the iframe see-through on dark websites', () => {
    expect(iframeSnippet(mockBookingPage)).toContain('color-scheme:normal')
  })

  it('escapes the title in the embed code', () => {
    expect(embedSnippet({ ...mockBookingPage, title: '"><script>' })).toContain(
      'title="&quot;>&lt;script>"',
    )
  })
})

describe('the form builder', () => {
  const texts = (en: string, de = '') => ({ en, de })
  /** Kind (Online, On site) → Address after "On site" → Floor after "On site". */
  function flow(): FormDraft {
    const kind = newField('select', texts('Kind', 'Art'))
    kind.options = [newOption(texts('Online')), newOption(texts('On site', 'Vor Ort'))]
    const showIf = { field: kind.id, options: [kind.options[1]!.id] }
    const fields = [
      kind,
      { ...newField('address', texts('Address')), showIf },
      { ...newField('text', texts('Floor')), showIf },
    ]
    return { fields, defaultCountry: '', detailsInEvent: false }
  }

  it('makes keys for new fields and options and points conditions at them', () => {
    expect(formRequest(flow(), 'en').fields).toMatchObject([
      {
        key: 'kind',
        translations: { de: { label: 'Art' } },
        options: [
          { key: 'online', translations: null },
          { key: 'on_site', translations: { de: 'Vor Ort' } },
        ],
      },
      { key: 'address', showIf: { field: 'kind', options: ['on_site'] } },
      { key: 'floor', showIf: { field: 'kind', options: ['on_site'] } },
    ])
  })

  it('keeps keys and flows when labels change', () => {
    const form = formFromResponse(mockBookingPage)
    const topic = form.fields.find((f) => f.key === 'topic')!
    topic.label.en = 'Reason'
    topic.options[1]!.label.en = 'Donation'
    const fields = formRequest(form, 'en').fields!
    expect(fields.find((f) => f.label === 'Reason')?.key).toBe('topic')
    expect(fields.find((f) => f.key === 'company')?.showIf).toEqual({
      field: 'topic',
      options: ['sponsoring'],
    })
  })

  it('says what broke a condition', () => {
    const { fields } = flow()
    const [kind, address, floor] = fields as [never, never, never]
    const keyOf = (list: typeof fields, index: number) => conditionError(list, index, 'en')?.key
    expect(keyOf(fields, 1)).toBeUndefined()
    expect(keyOf([address, kind], 0)).toBe('conditionOrder')
    expect(keyOf([address, floor], 0)).toBe('conditionGone')
    const online = { ...fields[0]!, options: fields[0]!.options.slice(0, 1) }
    expect(keyOf([online, address], 1)).toBe('conditionOptions')
    expect(fields.map((f) => flowDepth(fields, f))).toEqual([0, 1, 1])
  })

  it('checks labels and options', () => {
    const form = flow()
    const [kind, address] = form.fields
    kind!.options[1]!.label = texts('Online')
    address!.label = texts(' ')
    const errors = validateForm(form, 'en')
    expect(errors[`fields.${kind!.id}.options`]?.key).toBe('options')
    expect(errors[`fields.${address!.id}.label`]?.key).toBe('required')
  })

  it('previews in the language of the guest, with the main text where it is missing', () => {
    const fields = previewFields(flow(), 'de', 'en', () => '?')
    expect(fields.map((f) => f.label)).toEqual(['Art', 'Address', 'Floor'])
    expect(fields[0]!.options?.map((o) => o.label)).toEqual(['Online', 'Vor Ort'])
  })

  it('takes the texts along when the main language changes', () => {
    const moved = moveForm(flow(), 'en', 'de')
    expect(moved.fields.map((f) => f.label.de)).toEqual(['Art', 'Address', 'Floor'])
    expect(moved.fields[0]!.label.en).toBe('Kind')
  })
})

describe('flows and languages for guests', () => {
  const pick = field('select', { key: 'kind', options: [{ key: 'a', label: 'A' }] })
  const on = (key: string, source: string, option: string) =>
    field('text', { key, required: true, showIf: { field: source, options: [option] } })

  it('neither checks nor sends answers of another flow', () => {
    const fields = [pick, on('more', 'kind', 'a')]
    expect(validateAnswers('Mia', fields, { kind: '', more: '' }, null)).toEqual({})
    expect(Object.keys(validateAnswers('Mia', fields, { kind: 'a', more: '' }, null))).toEqual([
      'answers.more',
    ])
    expect(answersBody(fields, { kind: '', more: 'left over' })).toEqual({})
    expect(answersBody(fields, { kind: 'a', more: 'x' })).toEqual({ kind: 'a', more: 'x' })
  })

  it('leaves out a flow whose own select is not asked', () => {
    const inner = field('select', {
      key: 'inner',
      options: [{ key: 'b', label: 'B' }],
      showIf: { field: 'kind', options: ['a'] },
    })
    const fields = [pick, inner, on('deep', 'inner', 'b')]
    expect(answersBody(fields, { kind: '', inner: 'b', deep: 'x' })).toEqual({})
    expect(answersBody(fields, { kind: 'a', inner: 'b', deep: 'x' })).toEqual({
      kind: 'a',
      inner: 'b',
      deep: 'x',
    })
  })

  it('shows translations and falls back to the main text', () => {
    const page = localizePage(mockBookingPage as never, 'de')
    expect(page.title).toBe('Erstgespräch')
    expect(page.location).toBe('Clubhouse')
    const topic = page.fields.find((f) => f.key === 'topic')!
    expect(topic.options?.map((o) => o.label)).toEqual([
      'Mitgliedschaft',
      'Sponsoring',
      'Etwas anderes',
    ])
    expect(localizePage(mockBookingPage as never, 'fr').title).toBe('First call')
  })
})
