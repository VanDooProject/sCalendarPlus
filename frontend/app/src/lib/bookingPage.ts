import type { BookingPageResponse, SaveBookingPageRequest } from '@scalendarplus/api-client'
import type { Locale } from '@/i18n'
import {
  emptyTexts,
  isLocale,
  mainText,
  makeTexts,
  translationsOf,
  type Texts,
} from './bookingTexts'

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

export interface TimeRange {
  start: string
  end: string
}

export interface DateHours {
  date: string
  ranges: TimeRange[]
}

/** Storage of appointments: here, or only in a remote calendar whose connection is gone. Else a remote calendar's id. */
export const storedHere = 'here'
export const disconnected = 'disconnected'

/** `appointment`: guests pick a free time; `event`: they register for events. Fixed when creating. */
export type PageKind = 'appointment' | 'event'

export interface PageDraft {
  kind: PageKind
  requiresApproval: boolean
  /** Guests per date; empty: unlimited. */
  maxAttendees: string
  waitlist: boolean
  calendarId: string
  storage: string
  /** Of all texts of the page, also of its form. */
  language: Locale
  title: Texts
  slug: string
  description: Texts
  location: Texts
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
  busyCalendarIds: string[]
  /** Empty: the instance's default. */
  guestDataDays: string
  nameInEvent: boolean
  controller: string
  privacyUrl: string
  /** Empty: the product's look. */
  brandId: string
  weekly: Record<Weekday, TimeRange[]>
  dates: DateHours[]
}

/** Monday to Friday, 9 to 17, one hour. */
export function newPage(calendarId: string, timeZone: string, language: Locale): PageDraft {
  const office = () => [{ start: '09:00', end: '17:00' }]
  return {
    kind: 'appointment',
    requiresApproval: false,
    maxAttendees: '',
    waitlist: false,
    calendarId,
    storage: storedHere,
    language,
    title: emptyTexts(),
    slug: '',
    description: emptyTexts(),
    location: emptyTexts(),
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
    busyCalendarIds: [],
    guestDataDays: '',
    nameInEvent: false,
    controller: '',
    privacyUrl: '',
    brandId: '',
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
  }
}

const text = (value: number | null | undefined) => (value == null ? '' : String(value))

export const pageLanguage = (page: BookingPageResponse): Locale =>
  isLocale(page.language) ? page.language : 'en'

export function fromResponse(page: BookingPageResponse): PageDraft {
  const language = pageLanguage(page)
  const texts = (member: 'title' | 'description' | 'location') =>
    makeTexts((l) => (l === language ? page[member] : page.translations[l]?.[member]) ?? '')
  return {
    kind: page.kind === 'event' ? 'event' : 'appointment',
    requiresApproval: page.requiresApproval,
    maxAttendees: text(page.maxAttendees),
    waitlist: page.waitlist,
    calendarId: page.calendarId,
    storage: page.remoteOnly ? (page.remoteCalendarId ?? disconnected) : storedHere,
    language,
    title: texts('title'),
    slug: page.slug,
    description: texts('description'),
    location: texts('location'),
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
    busyCalendarIds: [...page.busyCalendarIds],
    guestDataDays: String(page.guestDataDays),
    nameInEvent: page.nameInEvent,
    controller: page.controller ?? '',
    privacyUrl: page.privacyUrl ?? '',
    brandId: page.brandId ?? '',
    weekly: Object.fromEntries(
      weekdays.map((day) => [
        day,
        page.weeklyHours.filter((h) => h.day === day).map(({ start, end }) => ({ start, end })),
      ]),
    ) as Record<Weekday, TimeRange[]>,
    dates: page.dateHours.map((d) => ({ date: d.date, ranges: d.ranges.map((r) => ({ ...r })) })),
  }
}

/** What the form tab saves; the settings tab sends it back unchanged, and the other way round. */
export type FormPart = Pick<SaveBookingPageRequest, 'fields' | 'defaultCountry' | 'detailsInEvent'>

export function toRequest(draft: PageDraft, form: FormPart): SaveBookingPageRequest {
  const { language } = draft
  const own = (texts: Texts) => mainText(texts, language) || null
  const event = draft.kind === 'event'
  return {
    language,
    title: mainText(draft.title, language),
    translations: translationsOf(language, (l) => {
      const [title, description, location] = [draft.title, draft.description, draft.location].map(
        (texts) => texts[l].trim() || null,
      )
      return title || description || location ? { title, description, location } : null
    }),
    slug: draft.slug.trim() || null,
    description: own(draft.description),
    location: own(draft.location),
    active: draft.active,
    timeZone: draft.timeZone,
    requiresApproval: event && draft.requiresApproval,
    maxAttendees: event ? number(draft.maxAttendees) : null,
    waitlist: event && draft.waitlist,
    durationMinutes: Number(draft.duration),
    slotIntervalMinutes: number(draft.interval),
    bufferBeforeMinutes: number(draft.bufferBefore) ?? 0,
    bufferAfterMinutes: number(draft.bufferAfter) ?? 0,
    minNoticeMinutes: Math.round((number(draft.noticeHours) ?? 0) * 60),
    maxDaysAhead: number(draft.maxDaysAhead),
    maxPerDay: number(draft.maxPerDay),
    allDayEventsBlock: draft.allDayEventsBlock,
    busyCalendarIds: draft.busyCalendarIds.filter((id) => id !== draft.calendarId),
    guestDataDays: number(draft.guestDataDays),
    nameInEvent: draft.nameInEvent,
    controller: draft.controller.trim() || null,
    privacyUrl: draft.privacyUrl.trim() || null,
    remoteOnly: draft.storage !== storedHere,
    remoteCalendarId: [storedHere, disconnected].includes(draft.storage) ? null : draft.storage,
    brandId: draft.brandId || null,
    weeklyHours: weekdays.flatMap((day) => draft.weekly[day].map((range) => ({ day, ...range }))),
    dateHours: draft.dates.map((d) => ({ date: d.date, ranges: d.ranges })),
    ...form,
  }
}

/** Message key below `bookingPages.errors` with its parameters. */
export interface PageError {
  key:
    | 'required'
    | 'range'
    | 'slug'
    | 'hours'
    | 'date'
    | 'duplicateDate'
    | 'options'
    | 'maxBelowMin'
    | 'conditionGone'
    | 'conditionOrder'
    | 'conditionOptions'
    | 'url'
    | 'pattern'
  params?: Record<string, number>
}

export const number = (value: string) =>
  value.trim() === '' ? null : Number(value.replace(',', '.'))

/** Checks a number as typed. */
export function rangeError(
  value: string,
  min: number,
  max: number,
  { optional = false, decimals = false } = {},
): PageError | null {
  if (value.trim() === '') return optional ? null : { key: 'required' }
  const parsed = (decimals ? /^\d+([.,]\d+)?$/ : /^\d+$/).test(value.trim())
    ? number(value.trim())!
    : NaN
  return parsed >= min && parsed <= max ? null : { key: 'range', params: { min, max } }
}

const isWebAddress = (value: string) => /^https?:\/\//i.test(value) && URL.canParse(value)

/** Errors by control: a member of the draft, `weekly.{day}` or `dates.{i}`. */
export function validatePage(draft: PageDraft): Record<string, PageError> {
  const errors: Record<string, PageError> = {}
  const range = (path: string, ...check: Parameters<typeof rangeError>) => {
    const error = rangeError(...check)
    if (error) errors[path] = error
  }
  const hours = (path: string, ranges: readonly TimeRange[]) => {
    if (ranges.some((r) => !r.start || !r.end || r.end <= r.start)) errors[path] = { key: 'hours' }
  }

  const checkCommon = () => {
    range('noticeHours', draft.noticeHours, 0, 2160, { decimals: true })
    range('maxDaysAhead', draft.maxDaysAhead, 1, 365)
    range('guestDataDays', draft.guestDataDays, 1, 1095, { optional: true })
    if (draft.privacyUrl.trim() && !isWebAddress(draft.privacyUrl.trim()))
      errors.privacyUrl = { key: 'url' }
  }

  if (!draft.calendarId) errors.calendarId = { key: 'required' }
  if (!mainText(draft.title, draft.language)) errors.title = { key: 'required' }
  const slug = draft.slug.trim()
  if (slug && (!/^[a-z0-9]+(-[a-z0-9]+)*$/.test(slug) || slug.length < 3 || slug.length > 60))
    errors.slug = { key: 'slug' }
  if (draft.kind === 'event') {
    range('maxAttendees', draft.maxAttendees, 1, 10_000, { optional: true })
    checkCommon()
    return errors
  }
  range('duration', draft.duration, 5, 1440)
  range('interval', draft.interval, 5, 1440, { optional: true })
  range('bufferBefore', draft.bufferBefore, 0, 1440)
  range('bufferAfter', draft.bufferAfter, 0, 1440)
  range('maxPerDay', draft.maxPerDay, 1, 1000, { optional: true })
  checkCommon()
  for (const day of weekdays) hours(`weekly.${day}`, draft.weekly[day])
  draft.dates.forEach((d, i) => {
    if (!d.date) errors[`dates.${i}`] = { key: 'date' }
    else if (draft.dates.some((other, j) => j < i && other.date === d.date))
      errors[`dates.${i}`] = { key: 'duplicateDate' }
    else hours(`dates.${i}`, d.ranges)
  })
  return errors
}

const escapeAttribute = (value: string) =>
  value.replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;')

/** Code for the owner's website: the script fits the height; the iframe works without scripts. */
export const embedSnippet = (page: BookingPageResponse) =>
  `<scal-booking page="${escapeAttribute(page.slug)}" title="${escapeAttribute(page.title)}"></scal-booking>\n<script async src="${page.scriptUrl}"></script>`

/**
 * The two values a Wix custom element asks for. The page is in the script's address, because not
 * every Wix user can set attributes; `embed.js` then defines a tag of its own for the page.
 */
export const wixElement = (page: BookingPageResponse) => ({
  serverUrl: `${page.scriptUrl}?page=${encodeURIComponent(page.slug)}`,
  tagName: `scal-booking-${page.slug}`,
})

export const iframeSnippet = (page: BookingPageResponse) =>
  `<iframe src="${page.embedUrl}" title="${escapeAttribute(page.title)}" style="width:100%;height:900px;border:0;color-scheme:normal"></iframe>`
