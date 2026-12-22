import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import type { ErrorCode } from '../index'
import { mockProblem } from './auth'
import { publicLook } from './brands'
import { mockCalendar, mockCalendars } from './calendars'

type Page = components['schemas']['BookingPageResponse']
type Settings = components['schemas']['SaveBookingPageRequest']
type Booking = components['schemas']['BookingResponse']
type Guest = components['schemas']['GuestBookingResponse']
type DateEntry = components['schemas']['BookingDateResponse']
type Field = components['schemas']['BookingFieldEntry']

const origin = () => (typeof location === 'undefined' ? 'http://localhost' : location.origin)

/** Fields of most types, one flow (sponsoring), a hidden field and German texts. */
const fields: Field[] = [
  {
    key: 'email',
    type: 'email',
    label: 'Email',
    required: true,
    hidden: false,
    translations: { de: { label: 'E-Mail' } },
  },
  {
    key: 'phone',
    type: 'phone',
    label: 'Phone',
    required: true,
    hidden: false,
    translations: { de: { label: 'Telefon' } },
  },
  {
    key: 'topic',
    type: 'select',
    label: 'What is it about?',
    required: false,
    hidden: false,
    translations: { de: { label: 'Worum geht es?' } },
    options: [
      { key: 'membership', label: 'Membership', translations: { de: 'Mitgliedschaft' } },
      { key: 'sponsoring', label: 'Sponsoring' },
      { key: 'other', label: 'Something else', translations: { de: 'Etwas anderes' } },
    ],
  },
  {
    key: 'company',
    type: 'text',
    label: 'Company',
    required: true,
    hidden: false,
    translations: { de: { label: 'Firma' } },
    showIf: { field: 'topic', options: ['sponsoring'] },
  },
  {
    key: 'address',
    type: 'address',
    label: 'Address',
    required: false,
    hidden: false,
    translations: { de: { label: 'Adresse' } },
  },
  {
    key: 'invoice',
    type: 'billing_address',
    label: 'Billing address',
    required: true,
    hidden: false,
    translations: { de: { label: 'Rechnungsadresse' } },
  },
  { key: 'referrer', type: 'text', label: 'Who sent you?', required: false, hidden: true },
  {
    key: 'message',
    type: 'textarea',
    label: 'Message',
    required: false,
    hidden: false,
    help: 'Anything we should prepare?',
    maxLength: 500,
    translations: { de: { label: 'Nachricht', help: 'Sollen wir etwas vorbereiten?' } },
  },
  {
    key: 'terms',
    type: 'checkbox',
    label: 'I agree to the club rules',
    required: true,
    hidden: false,
    translations: { de: { label: 'Ich stimme den Vereinsregeln zu' } },
  },
]

export const mockFileLimits: components['schemas']['BookingFileLimitsResponse'] = {
  maxCount: 3,
  maxBytes: 5 * 1024 * 1024,
  types: ['application/pdf', 'image/jpeg', 'image/png', 'image/webp'],
  days: 14,
}

/** An active booking page of {@link mockCalendar} (30 min before, 1 h after) with every kind of field. */
export const mockBookingPage: Page = {
  id: '0192f2c4-0000-7000-8000-000000000801',
  kind: 'appointment',
  requiresApproval: false,
  maxAttendees: null,
  waitlist: false,
  calendarId: mockCalendar.id,
  slug: 'first-call',
  url: `${origin()}/book/first-call`,
  embedUrl: `${origin()}/embed/book/first-call`,
  scriptUrl: `${origin()}/embed.js`,
  title: 'First call',
  description: 'Get to know the club.',
  location: 'Clubhouse',
  language: 'en',
  translations: { de: { title: 'Erstgespräch', description: 'Lerne den Verein kennen.' } },
  active: true,
  takenDownAt: null,
  timeZone: 'Europe/Berlin',
  durationMinutes: 60,
  slotIntervalMinutes: 30,
  bufferBeforeMinutes: 30,
  bufferAfterMinutes: 60,
  minNoticeMinutes: 0,
  maxDaysAhead: 60,
  maxPerDay: null,
  allDayEventsBlock: true,
  detailsInEvent: false,
  nameInEvent: false,
  guestDataDays: 90,
  controller: 'FC Lions, office@fc-lions.example',
  privacyUrl: 'https://fc-lions.example/privacy',
  remoteOnly: false,
  remoteCalendarId: null,
  files: mockFileLimits,
  defaultCountry: 'AT',
  brandId: null,
  busyCalendarIds: [],
  weeklyHours: ['monday', 'tuesday', 'wednesday', 'thursday', 'friday'].map((day) => ({
    day,
    start: '09:00',
    end: '17:00',
  })),
  dateHours: [],
  fields,
  createdAt: '2026-10-01T08:00:00Z',
  updatedAt: '2026-10-01T08:00:00Z',
}

/** A page for registrations: approval, 12 places per date and a waiting list. */
export const mockWorkshopPage: Page = {
  ...mockBookingPage,
  id: '0192f2c4-0000-7000-8000-000000000802',
  kind: 'event',
  requiresApproval: true,
  maxAttendees: 12,
  waitlist: true,
  slug: 'pottery',
  url: `${origin()}/book/pottery`,
  embedUrl: `${origin()}/embed/book/pottery`,
  title: 'Pottery workshop',
  description: 'Two hours at the wheel. Clay and tools are included.',
  location: 'Studio 2',
  translations: { de: { title: 'Töpferkurs' } },
  weeklyHours: [],
  fields: fields.filter((f) => ['email', 'message'].includes(f.key)),
}

/** An event of {@link mockWorkshopPage} with its dates. */
export interface MockLinkedEvent {
  pageId: string
  eventId: string
  title: string
  recurring: boolean
  maxAttendees: number | null
  dates: { key: string; recurrenceId: string | null; start: string; end: string }[]
}

const seriesId = '0192f2c4-0000-7000-8000-000000000911'
const singleId = '0192f2c4-0000-7000-8000-000000000912'

/** A weekly series with three dates, and a single event with one place. */
const linkedEvents = (): MockLinkedEvent[] => [
  {
    pageId: mockWorkshopPage.id,
    eventId: seriesId,
    title: 'Pottery workshop',
    recurring: true,
    maxAttendees: null,
    dates: ['05', '12', '19'].map((d) => ({
      key: `${seriesId}:2099-03-${d}T17:00:00Z`,
      recurrenceId: `2099-03-${d}T17:00:00Z`,
      start: `2099-03-${d}T17:00:00Z`,
      end: `2099-03-${d}T19:00:00Z`,
    })),
  },
  {
    pageId: mockWorkshopPage.id,
    eventId: singleId,
    title: 'Glazing day',
    recurring: false,
    maxAttendees: 1,
    dates: [
      {
        key: singleId,
        recurrenceId: null,
        start: '2099-04-10T08:00:00Z',
        end: '2099-04-10T14:00:00Z',
      },
    ],
  },
]

/** Token of the appointment link of {@link mockBooking}. */
export const mockBookingToken = 'mock-booking-token'

/** An appointment of {@link mockBookingPage}. */
export const mockBooking: Booking = {
  id: '0192f2c4-0000-7000-8000-000000000901',
  eventId: '0192f2c4-0000-7000-8000-000000000902',
  start: '2099-03-02T09:00:00Z',
  end: '2099-03-02T10:00:00Z',
  name: 'Gina Guest',
  email: 'gina@example.test',
  answers: [
    {
      key: 'email',
      type: 'email',
      label: 'Email',
      text: 'gina@example.test',
      address: null,
      files: null,
    },
    {
      key: 'phone',
      type: 'phone',
      label: 'Phone',
      text: '+4315136100',
      address: null,
      files: null,
    },
    {
      key: 'invoice',
      type: 'billing_address',
      label: 'Billing address',
      text: 'Gina Guest\nRing 1\n1010 Wien\nAT',
      address: {
        street: 'Ring 1',
        line2: null,
        postalCode: '1010',
        city: 'Wien',
        region: null,
        country: 'AT',
        name: 'Gina Guest',
        company: null,
        vatId: null,
      },
      files: null,
    },
    {
      key: 'terms',
      type: 'checkbox',
      label: 'I agree to the club rules',
      text: 'true',
      address: null,
      files: null,
    },
  ],
  status: 'confirmed',
  message: null,
  cancelledBy: null,
  customer: false,
  deleteAfter: '2099-05-31T10:00:00Z',
  remoteOnly: false,
  createdAt: '2026-10-01T09:00:00Z',
}

const guest = (n: number, name: string, status: string, date: MockLinkedEvent['dates'][0]) => ({
  booking: {
    ...mockBooking,
    id: `0192f2c4-0000-7000-8000-00000000092${n}`,
    eventId: date.key.split(':')[0]!,
    start: date.start,
    end: date.end,
    name,
    email: `${name.split(' ')[0]!.toLowerCase()}@example.test`,
    answers: [
      { ...mockBooking.answers[0]!, text: `${name.split(' ')[0]!.toLowerCase()}@example.test` },
    ],
    status,
  } satisfies Booking,
  pageId: mockWorkshopPage.id,
  token: `mock-registration-${n}`,
  date: date.key,
})

/** Registrations: two confirmed and one waiting for approval on the first date, one on the full one. */
const registrations = () => {
  const [series, single] = linkedEvents()
  return [
    guest(1, 'Ada Ahorn', 'confirmed', series!.dates[0]!),
    guest(2, 'Ben Buche', 'confirmed', series!.dates[0]!),
    guest(3, 'Cem Tanne', 'pending', series!.dates[0]!),
    guest(4, 'Dora Linde', 'confirmed', single!.dates[0]!),
  ]
}

/** A connected remote calendar that can hold appointments; add it to `mockBookings.remoteCalendars`. */
export const mockRemoteCalendar: components['schemas']['BookingRemoteCalendarResponse'] = {
  id: '0192f2c4-0000-7000-8000-000000000a01',
  name: 'Work',
  account: 'Example Mail',
  needsReconnect: false,
}

export interface MockBookingsState {
  remoteCalendars: components['schemas']['BookingRemoteCalendarResponse'][]
  /** The remote calendar of remote-only pages gives no answer. */
  remoteDown: boolean
  pages: { page: Page; version: number }[]
  bookings: { booking: Booking; pageId: string; token: string; date?: string }[]
  /** Events of the pages for registrations. */
  linked: MockLinkedEvent[]
  /** Answers of `emailSent`: false like an instance without mail. */
  emailEnabled: boolean
  uploads: { token: string; name: string; size: number }[]
}

const initialState = (): MockBookingsState => ({
  pages: [
    { page: { ...mockBookingPage }, version: 1 },
    { page: { ...mockWorkshopPage }, version: 1 },
  ],
  bookings: [
    { booking: { ...mockBooking }, pageId: mockBookingPage.id, token: mockBookingToken },
    ...registrations(),
  ],
  linked: linkedEvents(),
  emailEnabled: true,
  uploads: [],
  remoteCalendars: [],
  remoteDown: false,
})

/** Mutable booking pages and appointments of the mocks (reset with {@link resetMockBookings}). */
export const mockBookings: MockBookingsState = initialState()

export function resetMockBookings(): void {
  Object.assign(mockBookings, initialState())
}

const day = 86_400_000
const iso = (time: number) => new Date(time).toISOString().replace('.000Z', 'Z')
const isoDate = (time: number) => iso(time).slice(0, 10)

/** Simplified: every hour from 08:00Z to 14:00Z on weekdays from tomorrow, minus booked times. */
function slots(page: Page, from: string, to: string) {
  const taken = mockBookings.bookings
    .filter((b) => b.booking.status === 'confirmed')
    .map((b) => b.booking.start)
  const items: { start: string; end: string }[] = []
  const first = Math.max(Date.parse(from), Date.parse(isoDate(Date.now())) + day)
  const last = Math.min(Date.parse(to), Date.parse(isoDate(Date.now())) + page.maxDaysAhead * day)
  for (let date = first; date <= last; date += day) {
    if ([0, 6].includes(new Date(date).getUTCDay())) continue
    for (let hour = 8; hour <= 14; hour++) {
      const start = date + hour * 3_600_000
      if (taken.includes(iso(start))) continue
      items.push({ start: iso(start), end: iso(start + page.durationMinutes * 60_000) })
    }
  }
  return items
}

/** The dates of a page with their numbers of guests, by start. */
export function datesOf(page: Page): DateEntry[] {
  return mockBookings.linked
    .filter((e) => e.pageId === page.id)
    .flatMap((e) =>
      e.dates.map((d) => {
        const count = (status: string) =>
          mockBookings.bookings.filter((b) => b.date === d.key && b.booking.status === status)
            .length
        const maxAttendees = e.maxAttendees ?? page.maxAttendees
        const full = maxAttendees !== null && count('confirmed') >= maxAttendees
        const closed = Date.parse(d.start) - page.minNoticeMinutes * 60_000 <= Date.now()
        return {
          ...d,
          eventId: e.eventId,
          title: e.title,
          maxAttendees,
          confirmed: count('confirmed'),
          pending: count('pending'),
          waitlisted: count('waitlisted'),
          state: closed ? 'closed' : !full ? 'open' : page.waitlist ? 'waitlist' : 'full',
          cancelled: false,
          url: `${page.url}?date=${encodeURIComponent(d.key)}`,
        }
      }),
    )
    .sort((a, b) => a.start.localeCompare(b.start))
}

const datesResponse = (page: Page): components['schemas']['BookingDatesResponse'] => ({
  events: mockBookings.linked
    .filter((e) => e.pageId === page.id)
    .map(({ eventId, title, recurring, maxAttendees }) => ({
      eventId,
      title,
      recurring,
      maxAttendees,
      problem: null,
    })),
  items: datesOf(page),
  truncated: false,
})

const guestView = (page: Page, booking: Booking): Guest => ({
  kind: page.kind,
  message: booking.message,
  pageSlug: page.slug,
  title: page.title,
  location: page.location,
  name: booking.name,
  start: booking.start,
  end: booking.end,
  timeZone: page.timeZone,
  status: booking.status,
  canCancel:
    ['confirmed', 'pending', 'waitlisted'].includes(booking.status) &&
    Date.parse(booking.start) > Date.now() &&
    !(booking.remoteOnly && !page.remoteCalendarId),
  mayHaveChanged:
    booking.status === 'confirmed' &&
    booking.remoteOnly &&
    (mockBookings.remoteDown || !page.remoteCalendarId),
  ...publicLook(page.brandId),
})

function fromSettings(
  s: Settings,
): Omit<Page, 'id' | 'kind' | 'calendarId' | 'takenDownAt' | 'createdAt' | 'updatedAt'> {
  const slug = s.slug ?? `${s.title.toLowerCase().replace(/[^a-z0-9]+/g, '-')}-mock`
  return {
    slug,
    url: `${origin()}/book/${slug}`,
    embedUrl: `${origin()}/embed/book/${slug}`,
    scriptUrl: `${origin()}/embed.js`,
    title: s.title.trim(),
    description: s.description?.trim() || null,
    location: s.location?.trim() || null,
    language: s.language ?? 'en',
    translations: s.translations ?? {},
    active: s.active ?? true,
    timeZone: s.timeZone,
    requiresApproval: s.requiresApproval ?? false,
    maxAttendees: s.maxAttendees ?? null,
    waitlist: s.waitlist ?? false,
    durationMinutes: s.durationMinutes ?? 60,
    slotIntervalMinutes: s.slotIntervalMinutes ?? s.durationMinutes ?? 60,
    bufferBeforeMinutes: s.bufferBeforeMinutes ?? 0,
    bufferAfterMinutes: s.bufferAfterMinutes ?? 0,
    minNoticeMinutes: s.minNoticeMinutes ?? 0,
    maxDaysAhead: s.maxDaysAhead ?? 60,
    maxPerDay: s.maxPerDay ?? null,
    allDayEventsBlock: s.allDayEventsBlock ?? true,
    detailsInEvent: s.detailsInEvent ?? false,
    nameInEvent: s.nameInEvent ?? false,
    guestDataDays: s.guestDataDays ?? 90,
    controller: s.controller ?? null,
    privacyUrl: s.privacyUrl ?? null,
    remoteOnly: s.remoteOnly ?? false,
    remoteCalendarId: s.remoteCalendarId ?? null,
    defaultCountry: s.defaultCountry ?? null,
    brandId: s.brandId ?? null,
    busyCalendarIds: s.busyCalendarIds ?? [],
    weeklyHours: s.weeklyHours ?? [],
    dateHours: s.dateHours ?? [],
    files: mockFileLimits,
    fields: s.fields ?? [],
  }
}

const etag = (record: { page: Page; version: number }) =>
  `"booking-${record.page.id.slice(-4)}-${record.version}"`
const statusOf = {
  not_found: 404,
  conflict: 409,
  insufficient_permission: 403,
  token_invalid: 400,
  validation_failed: 400,
  precondition_failed: 412,
  precondition_required: 428,
  service_unavailable: 503,
} as const
type Failure = keyof typeof statusOf

/** Stateful handlers for `/booking-pages*` and the anonymous `/public/*` (docs/architecture/booking.md). */
export function bookingHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  const failure = (code: Failure, instance: string, extras = {}) =>
    [
      mockProblem(code satisfies ErrorCode, statusOf[code], instance, extras),
      { status: statusOf[code] },
    ] as const
  const find = (id: string) => mockBookings.pages.find((p) => p.page.id === id)
  const open = (slug: string) =>
    mockBookings.pages.find((p) => p.page.slug === slug && p.page.active && !p.page.takenDownAt)
      ?.page
  const slugTaken = (slug: string | null | undefined, id?: string) =>
    mockBookings.pages.some((p) => p.page.slug === slug && p.page.id !== id)
  const unreachable = (page: Page) =>
    page.remoteOnly && (mockBookings.remoteDown || !page.remoteCalendarId)
  const taken = { errors: { slug: ['This address is already taken.'] } }

  return [
    http.get('/api/v1/booking-pages', ({ response }) =>
      response(200).json({ items: mockBookings.pages.map((p) => p.page) }),
    ),
    http.post('/api/v1/booking-pages', async ({ request, response }) => {
      const instance = '/api/v1/booking-pages'
      const body = await request.json()
      const calendar = mockCalendars.calendars.find((c) => c.id === body.calendarId)
      if (!calendar) return response('default').json(...failure('not_found', instance))
      if (slugTaken(body.slug)) {
        return response('default').json(...failure('validation_failed', instance, taken))
      }
      const now = iso(Date.now())
      const record = {
        page: {
          ...fromSettings(body),
          id: crypto.randomUUID(),
          kind: body.kind ?? 'appointment',
          calendarId: body.calendarId,
          takenDownAt: null,
          createdAt: now,
          updatedAt: now,
        },
        version: 1,
      }
      mockBookings.pages.push(record)
      return response(201).json(record.page, { headers: { ETag: etag(record) } })
    }),
    http.get('/api/v1/booking-pages/remote-calendars', ({ response }) =>
      response(200).json({ items: mockBookings.remoteCalendars }),
    ),
    http.get('/api/v1/booking-pages/{id}', ({ params, response }) => {
      const record = find(params.id)
      if (!record) {
        return response('default').json(
          ...failure('not_found', `/api/v1/booking-pages/${params.id}`),
        )
      }
      return response(200).json(record.page, { headers: { ETag: etag(record) } })
    }),
    http.put('/api/v1/booking-pages/{id}', async ({ params, request, response }) => {
      const instance = `/api/v1/booking-pages/${params.id}`
      const record = find(params.id)
      if (!record) return response('default').json(...failure('not_found', instance))
      const ifMatch = request.headers.get('If-Match')
      if (ifMatch !== '*' && ifMatch !== etag(record)) {
        return response('default').json(
          ...failure(ifMatch ? 'precondition_failed' : 'precondition_required', instance),
        )
      }
      const body = await request.json()
      if (slugTaken(body.slug, record.page.id)) {
        return response('default').json(...failure('validation_failed', instance, taken))
      }
      record.page = {
        ...record.page,
        ...fromSettings({ ...body, slug: body.slug ?? record.page.slug }),
        updatedAt: iso(Date.now()),
      }
      record.version += 1
      return response(200).json(record.page, { headers: { ETag: etag(record) } })
    }),
    http.delete('/api/v1/booking-pages/{id}', ({ params, response }) => {
      if (!find(params.id)) {
        return response('default').json(
          ...failure('not_found', `/api/v1/booking-pages/${params.id}`),
        )
      }
      mockBookings.pages = mockBookings.pages.filter((p) => p.page.id !== params.id)
      return response(204).empty()
    }),
    http.get('/api/v1/booking-pages/{id}/bookings', ({ params, request, response }) => {
      const date = new URL(request.url).searchParams.get('date')
      return response(200).json({
        items: mockBookings.bookings
          .filter((b) => b.pageId === params.id && (!date || b.date === date))
          .map((b) => b.booking)
          .reverse(),
        nextCursor: null,
      })
    }),
    http.get('/api/v1/booking-pages/{id}/dates', ({ params, response }) => {
      const page = find(params.id)?.page
      return page
        ? response(200).json(datesResponse(page))
        : response('default').json(
            ...failure('not_found', `/api/v1/booking-pages/${params.id}/dates`),
          )
    }),
    http.put(
      '/api/v1/booking-pages/{id}/events/{eventId}',
      async ({ params, request, response }) => {
        const instance = `/api/v1/booking-pages/${params.id}/events/${params.eventId}`
        const page = find(params.id)?.page
        const { maxAttendees = null } = await request.json()
        const linked = mockBookings.linked.find((e) => e.eventId === params.eventId)
        const event = mockCalendars.events.find((e) => e.id === params.eventId)
        if (!page || (!linked && !event)) {
          return response('default').json(...failure('not_found', instance))
        }
        if (linked && linked.pageId !== page.id) {
          return response('default').json(...failure('conflict', instance))
        }
        if (linked) linked.maxAttendees = maxAttendees
        else {
          mockBookings.linked.push({
            pageId: page.id,
            eventId: event!.id,
            title: event!.title ?? '',
            recurring: false,
            maxAttendees,
            dates: [
              {
                key: event!.id,
                recurrenceId: null,
                start: event!.start.utc!,
                end: event!.end.utc!,
              },
            ],
          })
        }
        return response(200).json(datesResponse(page))
      },
    ),
    http.delete('/api/v1/booking-pages/{id}/events/{eventId}', ({ params, response }) => {
      mockBookings.linked = mockBookings.linked.filter((e) => e.eventId !== params.eventId)
      return response(204).empty()
    }),
    http.post('/api/v1/booking-pages/{id}/dates/cancel', async ({ request, response }) => {
      const { date, message = null } = await request.json()
      for (const e of mockBookings.linked) e.dates = e.dates.filter((d) => d.key !== date)
      for (const b of mockBookings.bookings.filter((b) => b.date === date)) {
        b.booking = { ...b.booking, status: 'cancelled', cancelledBy: 'host', message }
      }
      return response(204).empty()
    }),
    ...(['approve', 'decline'] as const).map((action) =>
      http.post(
        `/api/v1/booking-pages/{id}/bookings/{bookingId}/${action}`,
        async ({ params, request, response }) => {
          const instance = `/api/v1/booking-pages/${params.id}/bookings/${params.bookingId}/${action}`
          const record = mockBookings.bookings.find((b) => b.booking.id === params.bookingId)
          const page = find(params.id)?.page
          if (!record || !page) return response('default').json(...failure('not_found', instance))
          const date = datesOf(page).find((d) => d.key === record.date)
          if (action === 'approve' && date?.maxAttendees === date?.confirmed) {
            return response('default').json(...failure('conflict', instance))
          }
          const { message = null } = await request.json()
          record.booking = {
            ...record.booking,
            status: action === 'approve' ? 'confirmed' : 'declined',
            message,
          }
          return response(200).json(record.booking)
        },
      ),
    ),
    http.get('/api/v1/events/{id}/registrations', ({ params, request, response }) => {
      const recurrenceId = new URL(request.url).searchParams.get('recurrenceId')
      const page = find(
        mockBookings.linked.find((e) => e.eventId === params.id)?.pageId ?? '',
      )?.page
      const date =
        page &&
        datesOf(page).find((d) => d.eventId === params.id && d.recurrenceId === recurrenceId)
      return response(200).json({
        pageId: date ? page.id : null,
        canManage: !!date,
        date: date ?? null,
        names: date
          ? mockBookings.bookings
              .filter((b) => b.date === date.key && b.booking.status === 'confirmed')
              .map((b) => b.booking.name)
          : null,
      })
    }),
    http.post('/api/v1/booking-pages/{id}/bookings/{bookingId}/cancel', ({ params, response }) => {
      const record = mockBookings.bookings.find((b) => b.booking.id === params.bookingId)
      if (!record) {
        return response('default').json(
          ...failure('not_found', `/api/v1/booking-pages/${params.id}/bookings`),
        )
      }
      record.booking = { ...record.booking, status: 'cancelled', cancelledBy: 'host' }
      return response(200).json(record.booking)
    }),
    http.put(
      '/api/v1/booking-pages/{id}/bookings/{bookingId}/customer',
      async ({ params, request, response }) => {
        const { customer } = await request.json()
        const record = mockBookings.bookings.find((b) => b.booking.id === params.bookingId)
        for (const b of mockBookings.bookings.filter(
          (b) => b === record || (b.booking.email && b.booking.email === record?.booking.email),
        )) {
          b.booking = {
            ...b.booking,
            customer,
            deleteAfter: customer ? null : mockBooking.deleteAfter,
          }
        }
        return response(204).empty()
      },
    ),
    http.delete(
      '/api/v1/booking-pages/{id}/bookings/{bookingId}',
      ({ params, request, response }) => {
        const all = new URL(request.url).searchParams.get('allOfGuest') === 'true'
        const email = mockBookings.bookings.find((b) => b.booking.id === params.bookingId)?.booking
          .email
        mockBookings.bookings = mockBookings.bookings.filter(
          ({ booking }) =>
            booking.id !== params.bookingId && !(all && email && booking.email === email),
        )
        return response(204).empty()
      },
    ),

    http.get('/api/v1/public/booking-pages/{slug}', ({ params, response }) => {
      const page = open(params.slug)
      if (!page) {
        return response('default').json(
          ...failure('not_found', `/api/v1/public/booking-pages/${params.slug}`),
        )
      }
      const today = Date.parse(isoDate(Date.now()))
      return response(200).json({
        kind: page.kind,
        requiresApproval: page.requiresApproval,
        slug: page.slug,
        title: page.title,
        description: page.description,
        location: page.location,
        language: page.language,
        translations: page.translations,
        timeZone: page.timeZone,
        durationMinutes: page.durationMinutes,
        firstDate: isoDate(today),
        lastDate: isoDate(today + page.maxDaysAhead * day),
        defaultCountry: page.defaultCountry,
        ...publicLook(page.brandId),
        privacy: {
          controller: page.controller,
          policyUrl: page.privacyUrl,
          guestDataDays: page.guestDataDays,
          ipDays: 90,
          nameInEvent: page.remoteOnly || page.nameInEvent,
          detailsInEvent: page.remoteOnly || page.detailsInEvent,
          remoteOnly: page.remoteOnly,
        },
        files: page.fields.some((f) => f.type === 'file' && !f.hidden)
          ? (page.files ?? null)
          : null,
        fields: page.fields.filter((f) => !f.hidden),
      })
    }),
    http.get('/api/v1/public/booking-pages/{slug}/dates', ({ params, response }) => {
      const page = open(params.slug)
      if (!page) {
        return response('default').json(
          ...failure('not_found', `/api/v1/public/booking-pages/${params.slug}/dates`),
        )
      }
      return response(200).json({
        items: datesOf(page).map((d) => ({
          key: d.key,
          start: d.start,
          end: d.end,
          seatsLeft: d.maxAttendees === null ? null : Math.max(0, d.maxAttendees - d.confirmed),
          state: d.state,
        })),
        truncated: false,
      })
    }),
    http.get('/api/v1/public/booking-pages/{slug}/slots', ({ params, request, response }) => {
      const page = open(params.slug)
      const query = new URL(request.url).searchParams
      if (!page) {
        return response('default').json(
          ...failure('not_found', `/api/v1/public/booking-pages/${params.slug}/slots`),
        )
      }
      if (unreachable(page)) {
        return response('default').json(
          ...failure('service_unavailable', `/api/v1/public/booking-pages/${params.slug}/slots`),
        )
      }
      return response(200).json({
        timeZone: page.timeZone,
        items: slots(page, query.get('from') ?? '', query.get('to') ?? ''),
      })
    }),
    http.post(
      '/api/v1/public/booking-pages/{slug}/files',
      async ({ params, request, response }) => {
        const instance = `/api/v1/public/booking-pages/${params.slug}/files`
        const form = await (request as unknown as Request).formData()
        const file = form.get('file') as File
        if (!mockFileLimits.types.includes(file.type)) {
          return response('default').json(
            ...failure('validation_failed', instance, { errors: { file: ['Use a PDF.'] } }),
          )
        }
        const token = `mock-file-${mockBookings.uploads.length}`
        mockBookings.uploads.push({ token, name: file.name, size: file.size })
        return response(200).json({ token, name: file.name, size: file.size })
      },
    ),
    http.post(
      '/api/v1/public/booking-pages/{slug}/bookings',
      async ({ params, request, response }) => {
        const instance = `/api/v1/public/booking-pages/${params.slug}/bookings`
        const page = open(params.slug)
        if (!page) return response('default').json(...failure('not_found', instance))
        const body = await request.json()
        const answers = (body.answers ?? {}) as Record<string, unknown>
        // The real checks are the api's; the mocks refuse one well-formed but impossible number.
        if (String(answers.phone ?? '').startsWith('+43 000')) {
          return response('default').json(
            ...failure('validation_failed', instance, {
              errors: { 'answers.phone': ['Enter a valid phone number.'] },
            }),
          )
        }
        const event = page.kind === 'event'
        const chosen = event ? datesOf(page).find((d) => d.key === body.date) : undefined
        const start = iso(Date.parse(chosen?.start ?? body.start ?? '1970-01-01'))
        const date = start.slice(0, 10)
        if (unreachable(page)) {
          return response('default').json(...failure('service_unavailable', instance))
        }
        const slot = event
          ? chosen && { start: chosen.start, end: chosen.end }
          : slots(page, date, date).find((s) => s.start === start)
        if (!slot || chosen?.state === 'full' || chosen?.state === 'closed')
          return response('default').json(...failure('conflict', instance))
        const email = typeof answers.email === 'string' ? answers.email : null
        const booking: Booking = {
          ...mockBooking,
          ...slot,
          id: crypto.randomUUID(),
          eventId: chosen?.eventId ?? crypto.randomUUID(),
          status:
            chosen?.state === 'waitlist'
              ? 'waitlisted'
              : page.requiresApproval
                ? 'pending'
                : 'confirmed',
          // Remote-only: the guest's data is in the remote calendar alone.
          remoteOnly: page.remoteOnly,
          name: page.remoteOnly ? '' : body.name.trim(),
          email: page.remoteOnly ? null : email,
          answers: (page.remoteOnly ? [] : page.fields)
            .filter((f) => answers[f.key] !== undefined)
            .map((f) => ({
              key: f.key,
              type: f.type,
              label: f.label,
              files:
                f.type === 'file'
                  ? mockBookings.uploads
                      .filter((u) => (answers[f.key] as string[]).includes(u.token))
                      .map((u) => ({ id: u.token, name: u.name, size: u.size, available: true }))
                  : null,
              text:
                f.options?.find((o) => o.key === answers[f.key])?.label ??
                (typeof answers[f.key] === 'object' ? '…' : String(answers[f.key])),
              address: null,
            })),
          createdAt: iso(Date.now()),
        }
        const token = `mock-booking-${mockBookings.bookings.length}`
        mockBookings.bookings.push({ booking, pageId: page.id, token, date: chosen?.key })
        return response(201).json({
          booking: { ...guestView(page, booking), name: body.name.trim() },
          token,
          url: `${origin()}/appointment?token=${token}`,
          emailSent: mockBookings.emailEnabled && email !== null,
        })
      },
    ),
    ...(['lookup', 'cancel'] as const).map((action) =>
      http.post(`/api/v1/public/bookings/${action}`, async ({ request, response }) => {
        const { token } = await request.json()
        const record = mockBookings.bookings.find((b) => b.token === token)
        const page = record && find(record.pageId)?.page
        if (!record || !page) {
          return response('default').json(
            ...failure('token_invalid', `/api/v1/public/bookings/${action}`),
          )
        }
        if (action === 'cancel') {
          record.booking = { ...record.booking, status: 'cancelled', cancelledBy: 'guest' }
        }
        return response(200).json(guestView(page, record.booking))
      }),
    ),
  ]
}
