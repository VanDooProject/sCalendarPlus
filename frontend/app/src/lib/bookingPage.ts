import type {
  BookingFieldEntry,
  BookingPageResponse,
  SaveBookingPageRequest,
} from '@scalenderplus/api-client'

/** The settings form of a booking page: numbers as typed, hours per weekday. */
export const weekdays = [
  'monday',
  'tuesday',
  'wednesday',
  'thursday',
  'friday',
  'saturday',
  'sunday',
] as const
export type Weekday = (typeof weekdays)[number]

export const fieldTypes = [
  'text',
  'textarea',
  'email',
  'phone',
  'address',
  'billing_address',
  'number',
  'date',
  'url',
  'select',
  'checkbox',
] as const
export type FieldType = (typeof fieldTypes)[number]

export interface TimeRange {
  start: string
  end: string
}

export interface DateHours {
  date: string
  ranges: TimeRange[]
}

export interface FieldDraft {
  /** Stable while editing (list key); not sent. */
  id: number
  /** Empty for new fields: made from the label when saving. */
  key: string
  type: FieldType
  label: string
  required: boolean
  help: string
  minLength: string
  maxLength: string
  min: string
  max: string
  /** One choice per line. */
  options: string
}

export interface PageDraft {
  calendarId: string
  title: string
  slug: string
  description: string
  location: string
  active: boolean
  timeZone: string
  duration: string
  interval: string
  bufferBefore: string
  bufferAfter: string
  noticeHours: string
  maxDaysAhead: string
  maxPerDay: string
  allDayEventsBlock: boolean
  detailsInEvent: boolean
  defaultCountry: string
  busyCalendarIds: string[]
  weekly: Record<Weekday, TimeRange[]>
  dates: DateHours[]
  fields: FieldDraft[]
}

let nextId = 1

export function newField(type: FieldType, label = '', required = false): FieldDraft {
  return {
    id: nextId++,
    key: '',
    type,
    label,
    required,
    help: '',
    minLength: '',
    maxLength: '',
    min: '',
    max: '',
    options: '',
  }
}

/** Monday to Friday, 9 to 17, one hour; asks for the email address. */
export function newPage(
  calendarId: string,
  timeZone: string,
  emailLabel: string,
  country: string,
): PageDraft {
  const office = () => [{ start: '09:00', end: '17:00' }]
  return {
    calendarId,
    title: '',
    slug: '',
    description: '',
    location: '',
    active: true,
    timeZone,
    duration: '60',
    interval: '',
    bufferBefore: '0',
    bufferAfter: '0',
    noticeHours: '24',
    maxDaysAhead: '60',
    maxPerDay: '',
    allDayEventsBlock: true,
    detailsInEvent: false,
    defaultCountry: country,
    busyCalendarIds: [],
    weekly: {
      monday: office(),
      tuesday: office(),
      wednesday: office(),
      thursday: office(),
      friday: office(),
      saturday: [],
      sunday: [],
    },
    dates: [],
    fields: [newField('email', emailLabel, true)],
  }
}

const text = (value: number | null | undefined) => (value == null ? '' : String(value))

export function fromResponse(page: BookingPageResponse): PageDraft {
  return {
    calendarId: page.calendarId,
    title: page.title,
    slug: page.slug,
    description: page.description ?? '',
    location: page.location ?? '',
    active: page.active,
    timeZone: page.timeZone,
    duration: String(page.durationMinutes),
    interval:
      page.slotIntervalMinutes === page.durationMinutes ? '' : String(page.slotIntervalMinutes),
    bufferBefore: String(page.bufferBeforeMinutes),
    bufferAfter: String(page.bufferAfterMinutes),
    noticeHours: String(Math.round((page.minNoticeMinutes / 60) * 100) / 100),
    maxDaysAhead: String(page.maxDaysAhead),
    maxPerDay: text(page.maxPerDay),
    allDayEventsBlock: page.allDayEventsBlock,
    detailsInEvent: page.detailsInEvent,
    defaultCountry: page.defaultCountry ?? '',
    busyCalendarIds: [...page.busyCalendarIds],
    weekly: Object.fromEntries(
      weekdays.map((day) => [
        day,
        page.weeklyHours.filter((h) => h.day === day).map(({ start, end }) => ({ start, end })),
      ]),
    ) as Record<Weekday, TimeRange[]>,
    dates: page.dateHours.map((d) => ({ date: d.date, ranges: d.ranges.map((r) => ({ ...r })) })),
    fields: page.fields.map((f) => ({
      id: nextId++,
      key: f.key,
      type: f.type as FieldType,
      label: f.label,
      required: f.required,
      help: f.help ?? '',
      minLength: text(f.minLength),
      maxLength: text(f.maxLength),
      min: text(f.min),
      max: text(f.max),
      options: (f.options ?? []).join('\n'),
    })),
  }
}

/** `Straße & Nr.` → `strasse_nr`: readable, unique in the form, valid for the api. */
export function fieldKey(label: string, used: readonly string[]): string {
  const base =
    label
      .toLowerCase()
      .replace(/ß/g, 'ss')
      .normalize('NFKD')
      .replace(/\p{M}/gu, '')
      .replace(/[^a-z0-9]+/g, '_')
      .replace(/^[^a-z]+|_+$/g, '')
      .slice(0, 34)
      .replace(/_+$/, '') || 'field'
  let key = base
  for (let n = 2; used.includes(key); n++) key = `${base}_${n}`
  return key
}

const choices = (options: string) =>
  options
    .split('\n')
    .map((o) => o.trim())
    .filter(Boolean)
const number = (value: string) => (value.trim() === '' ? null : Number(value.replace(',', '.')))

/** Which extra settings a field type has. */
export const hasLength = (type: string) => type === 'text' || type === 'textarea'

export function toRequest(draft: PageDraft): SaveBookingPageRequest {
  const used = draft.fields.map((f) => f.key).filter(Boolean)
  const fields: BookingFieldEntry[] = draft.fields.map((f) => {
    const key = f.key || fieldKey(f.label, used)
    if (!f.key) used.push(key)
    return {
      key,
      type: f.type,
      label: f.label.trim(),
      required: f.required,
      help: f.help.trim() || null,
      minLength: hasLength(f.type) ? number(f.minLength) : null,
      maxLength: hasLength(f.type) ? number(f.maxLength) : null,
      min: f.type === 'number' ? number(f.min) : null,
      max: f.type === 'number' ? number(f.max) : null,
      options: f.type === 'select' ? choices(f.options) : null,
    }
  })
  return {
    title: draft.title.trim(),
    slug: draft.slug.trim() || null,
    description: draft.description.trim() || null,
    location: draft.location.trim() || null,
    active: draft.active,
    timeZone: draft.timeZone,
    durationMinutes: Number(draft.duration),
    slotIntervalMinutes: number(draft.interval),
    bufferBeforeMinutes: number(draft.bufferBefore) ?? 0,
    bufferAfterMinutes: number(draft.bufferAfter) ?? 0,
    minNoticeMinutes: Math.round((number(draft.noticeHours) ?? 0) * 60),
    maxDaysAhead: number(draft.maxDaysAhead),
    maxPerDay: number(draft.maxPerDay),
    allDayEventsBlock: draft.allDayEventsBlock,
    detailsInEvent: draft.detailsInEvent,
    defaultCountry: draft.defaultCountry || null,
    busyCalendarIds: draft.busyCalendarIds.filter((id) => id !== draft.calendarId),
    weeklyHours: weekdays.flatMap((day) => draft.weekly[day].map((range) => ({ day, ...range }))),
    dateHours: draft.dates.map((d) => ({ date: d.date, ranges: d.ranges })),
    fields,
  }
}

/** Message key below `bookingPages.errors` with its parameters. */
export interface PageError {
  key:
    'required' | 'range' | 'slug' | 'hours' | 'date' | 'duplicateDate' | 'options' | 'maxBelowMin'
  params?: Record<string, number>
}

/** Errors by control: a member of the draft, `weekly.{day}`, `dates.{i}` or `fields.{id}.{member}`. */
export function validatePage(draft: PageDraft): Record<string, PageError> {
  const errors: Record<string, PageError> = {}
  const required = (path: string, value: string) => {
    if (value.trim() === '') errors[path] = { key: 'required' }
  }
  const range = (
    path: string,
    value: string,
    min: number,
    max: number,
    { optional = false, decimals = false } = {},
  ) => {
    if (value.trim() === '') {
      if (!optional) errors[path] = { key: 'required' }
      return
    }
    const parsed = (decimals ? /^\d+([.,]\d+)?$/ : /^\d+$/).test(value.trim())
      ? number(value.trim())!
      : NaN
    if (!(parsed >= min && parsed <= max)) errors[path] = { key: 'range', params: { min, max } }
  }
  const hours = (path: string, ranges: readonly TimeRange[]) => {
    if (ranges.some((r) => !r.start || !r.end || r.end <= r.start)) errors[path] = { key: 'hours' }
  }

  required('calendarId', draft.calendarId)
  required('title', draft.title)
  const slug = draft.slug.trim()
  if (slug && (!/^[a-z0-9]+(-[a-z0-9]+)*$/.test(slug) || slug.length < 3 || slug.length > 60))
    errors.slug = { key: 'slug' }
  range('duration', draft.duration, 5, 1440)
  range('interval', draft.interval, 5, 1440, { optional: true })
  range('bufferBefore', draft.bufferBefore, 0, 1440)
  range('bufferAfter', draft.bufferAfter, 0, 1440)
  range('noticeHours', draft.noticeHours, 0, 2160, { decimals: true })
  range('maxDaysAhead', draft.maxDaysAhead, 1, 365)
  range('maxPerDay', draft.maxPerDay, 1, 1000, { optional: true })
  for (const day of weekdays) hours(`weekly.${day}`, draft.weekly[day])
  draft.dates.forEach((d, i) => {
    if (!d.date) errors[`dates.${i}`] = { key: 'date' }
    else if (draft.dates.some((other, j) => j < i && other.date === d.date))
      errors[`dates.${i}`] = { key: 'duplicateDate' }
    else hours(`dates.${i}`, d.ranges)
  })
  for (const f of draft.fields) {
    const path = `fields.${f.id}`
    required(`${path}.label`, f.label)
    if (hasLength(f.type)) {
      const limit = f.type === 'text' ? 500 : 5000
      range(`${path}.minLength`, f.minLength, 0, limit, { optional: true })
      range(`${path}.maxLength`, f.maxLength, 1, limit, { optional: true })
      if (!errors[`${path}.maxLength`] && f.minLength && f.maxLength && +f.maxLength < +f.minLength)
        errors[`${path}.maxLength`] = { key: 'maxBelowMin' }
    }
    if (f.type === 'number') {
      const [min, max] = [number(f.min), number(f.max)]
      if (Number.isNaN(min)) errors[`${path}.min`] = { key: 'required' }
      if (Number.isNaN(max)) errors[`${path}.max`] = { key: 'required' }
      if (min !== null && max !== null && max < min) errors[`${path}.max`] = { key: 'maxBelowMin' }
    }
    if (f.type === 'select') {
      const list = choices(f.options)
      if (list.length === 0 || list.length > 50 || new Set(list).size !== list.length)
        errors[`${path}.options`] = { key: 'options' }
    }
  }
  return errors
}

const escapeAttribute = (value: string) =>
  value.replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;')

/** Code for the owner's website: the script fits the height; the iframe works without scripts. */
export const embedSnippet = (page: BookingPageResponse) =>
  `<div data-scal-booking="${escapeAttribute(page.slug)}" data-title="${escapeAttribute(page.title)}"></div>\n<script async src="${page.scriptUrl}"></script>`

export const iframeSnippet = (page: BookingPageResponse) =>
  `<iframe src="${page.embedUrl}" title="${escapeAttribute(page.title)}" style="width:100%;height:900px;border:0"></iframe>`
