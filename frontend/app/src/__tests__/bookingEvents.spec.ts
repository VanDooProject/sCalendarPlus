import { afterEach, describe, expect, it } from 'vitest'
import {
  mockBookings,
  mockCalendars,
  mockEvent,
  mockWorkshopPage,
  resetMockAuth,
} from '@scalendarplus/api-client/mocks'
import { byTestId, click, mountApp, queryTestId, resetDom, submit, type, until } from './app'
import { useMockApi } from './msw'
import { repeatRule } from '@/lib/bookingDates'

useMockApi()
afterEach(resetDom)

const text = (id: string) => byTestId(id).textContent?.replace(/\s+/g, ' ').trim() ?? ''
const pagePath = `/booking/${mockWorkshopPage.id}`
const settings = () => mockBookings.pages[1]!.page
const dateButtons = () => [
  ...byTestId('booking-event-dates').querySelectorAll<HTMLButtonElement>('button'),
]
const dateKey = (event: number, date: number) => mockBookings.linked[event]!.dates[date]!.key

async function guest(path: string) {
  resetMockAuth({ signedIn: false })
  await mountApp(path)
}
async function register() {
  await type('booking-name', 'Eva Esche')
  await type('booking-email', 'eva@example.test')
  await submit('booking-form')
}

describe('registering as a guest', () => {
  it('picks a date and waits for the approval of the host', async () => {
    await guest('/book/pottery')
    await until(() => queryTestId('booking-event-dates') !== null)
    expect(dateButtons()).toHaveLength(4)
    expect(dateButtons()[0]!.textContent).toContain('10 places left')
    expect(dateButtons()[3]!.textContent).toContain('You can join the waiting list')
    dateButtons()[0]!.click()
    await until(() => queryTestId('booking-form') !== null)
    expect(text('booking-submit')).toBe('Request a place')
    await register()
    expect(text('booking-done')).toContain('The host still has to confirm your place.')
    expect(queryTestId('booking-ics')).toBeNull()
    expect(mockBookings.bookings.at(-1)).toMatchObject({
      date: dateKey(0, 0),
      booking: { name: 'Eva Esche', status: 'pending' },
    })
  })

  it('opens with the date of the link', async () => {
    settings().requiresApproval = false
    await guest(`/book/pottery?date=${encodeURIComponent(dateKey(0, 1))}`)
    await until(() => queryTestId('booking-form') !== null)
    expect(text('appointment-when')).toContain('March 12, 2099')
    await register()
    expect(text('booking-done')).toContain('You are registered')
    expect(queryTestId('booking-ics')).not.toBeNull()
  })

  it('offers the waiting list of a full date', async () => {
    await guest(`/book/pottery?date=${dateKey(1, 0)}`)
    await until(() => queryTestId('booking-waitlist-note') !== null)
    expect(text('booking-submit')).toBe('Join the waiting list')
    await register()
    expect(text('booking-done')).toContain('You are on the waiting list')
  })

  it('says so when the date of the link is full, and keeps the answers when it fills up', async () => {
    settings().waitlist = false
    await guest(`/book/pottery?date=${dateKey(1, 0)}`)
    await until(() => queryTestId('booking-date-unavailable') !== null)
    expect(dateButtons()[3]!.disabled).toBe(true)
    dateButtons()[1]!.click()
    await until(() => queryTestId('booking-form') !== null)
    settings().maxAttendees = 0
    await register()
    expect(text('booking-taken')).toContain('This date is no longer available.')
    settings().maxAttendees = 12
  })

  it('shows the decision and the message of the host', async () => {
    Object.assign(mockBookings.bookings[3]!.booking, {
      status: 'declined',
      message: 'Try the next one.',
    })
    await guest('/appointment?token=mock-registration-3')
    expect(text('appointment')).toContain('The host declined your registration.')
    expect(text('appointment-message')).toContain('Try the next one.')
    expect(queryTestId('appointment-cancel')).toBeNull()
  })
})

describe('managing registrations', () => {
  it('shows how full dates are, and leads to the guests of one', async () => {
    const { router } = await mountApp(`${pagePath}/dates`)
    await until(() => queryTestId('booking-dates') !== null)
    expect(text(`booking-date-${dateKey(0, 0)}`)).toContain(
      '2 of 12 places taken · 1 waiting for approval',
    )
    byTestId('booking-date-guests').click()
    await until(() => router.currentRoute.value.name === 'booking-appointments')
    await until(() => queryTestId('booking-list') !== null)
    expect(byTestId('booking-list').children).toHaveLength(3)
  })

  it('approves with a message', async () => {
    await mountApp(`${pagePath}/appointments`)
    await until(() => queryTestId('booking-approve') !== null)
    await click('booking-approve')
    await type('booking-decide-message', 'Bring an apron.')
    await click('booking-decide-confirm')
    await until(() => queryTestId('booking-approve') === null)
    expect(mockBookings.bookings[3]!.booking).toMatchObject({
      status: 'confirmed',
      message: 'Bring an apron.',
    })
    expect(text('booking-list')).toContain('Bring an apron.')
  })

  it('explains why a guest cannot be approved for a full date', async () => {
    settings().maxAttendees = 2
    await mountApp(`${pagePath}/appointments`)
    await until(() => queryTestId('booking-approve') !== null)
    await click('booking-approve')
    await click('booking-decide-confirm')
    expect(text('booking-decide-dialog')).toContain('All places of this date are taken')
  })

  it('creates an event with its own number of places', async () => {
    await mountApp(`${pagePath}/dates`)
    await until(() => queryTestId('booking-date-new') !== null)
    await click('booking-date-new')
    await submit('booking-date-form')
    expect(text('booking-date-form')).toContain('This field is required.')
    await type('booking-date-date', '2099-05-04')
    await type('booking-date-max', '6')
    await submit('booking-date-form')
    await until(() => queryTestId('booking-date-form') === null)
    const linked = mockBookings.linked.at(-1)!
    expect(linked).toMatchObject({ title: 'Pottery workshop', maxAttendees: 6 })
    expect(text(`booking-date-${linked.eventId}`)).toContain('0 of 6 places taken')
    expect(mockCalendars.events.at(-1)!.start.dateTime).toContain('2099-05-04T18:00')
  })

  it('cancels a date after asking, with a message for its guests', async () => {
    await mountApp(`${pagePath}/dates`)
    await until(() => queryTestId('booking-date-cancel') !== null)
    await click('booking-date-cancel')
    await type('booking-date-action-text', 'The kiln is broken.')
    await click('booking-date-action-confirm')
    await submit('booking-date-action-form').catch(() => undefined)
    await until(() => mockBookings.linked[0]!.dates.length === 2)
    expect(mockBookings.bookings[1]!.booking).toMatchObject({
      status: 'cancelled',
      message: 'The kiln is broken.',
    })
  })

  it('copies a page with its form for the next workshop', async () => {
    const { router } = await mountApp(`/booking/new?copy=${mockWorkshopPage.id}`)
    await until(() => queryTestId('booking-page-form') !== null)
    await type('booking-page-title', 'Raku workshop')
    await submit('booking-page-form')
    await until(() => router.currentRoute.value.name === 'booking-dates')
    expect(mockBookings.pages.at(-1)!.page).toMatchObject({
      kind: 'event',
      title: 'Raku workshop',
      requiresApproval: true,
      maxAttendees: 12,
      fields: settings().fields.map(({ key }) => ({ key })),
    })
  })

  it('creates a page for registrations without opening hours', async () => {
    await mountApp('/booking/new')
    await until(() => queryTestId('booking-page-form') !== null)
    expect(queryTestId('booking-page-duration')).not.toBeNull()
    byTestId('booking-page-kind-event').click()
    await until(() => queryTestId('booking-page-approval') !== null)
    expect(queryTestId('booking-page-duration')).toBeNull()
    await type('booking-page-title', 'Course')
    await type('booking-page-maxAttendees', '0')
    await submit('booking-page-form')
    expect(text('field-error')).toContain('1')
    await type('booking-page-maxAttendees', '8')
    await submit('booking-page-form')
    await until(() => mockBookings.pages.length === 3)
    expect(mockBookings.pages[2]!.page).toMatchObject({ kind: 'event', maxAttendees: 8 })
  })
})

it('shows the guests in the dialog of the event', async () => {
  mockBookings.linked[1]!.eventId = mockEvent.id
  mockBookings.linked[1]!.dates[0]!.key = mockEvent.id
  mockBookings.bookings[4]!.date = mockEvent.id
  await mountApp(`/e/${mockEvent.id}`)
  await until(() => queryTestId('event-registrations') !== null)
  expect(text('event-registrations')).toContain('1 of 1 places taken')
  expect(text('event-registration-names')).toBe('Dora Linde')
})

it('builds the rule of a new series', () => {
  expect(repeatRule('none', 4)).toBeNull()
  expect(repeatRule('biweekly', 4)).toBe('FREQ=WEEKLY;INTERVAL=2;COUNT=4')
  expect(repeatRule('monthly', null)).toBe('FREQ=MONTHLY')
})
