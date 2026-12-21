import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  mockBooking,
  mockBookingPage,
  mockBookings,
  mockBookingToken,
  mockCalendar,
  mockPersonalCalendar,
  resetMockAuth,
} from '@scalenderplus/api-client/mocks'
import {
  byTestId,
  click,
  mountApp,
  queryTestId,
  resetDom,
  settle,
  submit,
  type,
  until,
} from './app'
import { useMockApi } from './msw'

useMockApi()
afterEach(resetDom)

const text = (id: string) => byTestId(id).textContent?.replace(/\s+/g, ' ').trim() ?? ''
const heading = () => document.querySelector('h1')?.textContent?.trim()
const pagePath = `/booking/${mockBookingPage.id}`

async function select(id: string, value: string) {
  const control = byTestId(id) as HTMLSelectElement
  control.value = value
  control.dispatchEvent(new Event('change', { bubbles: true }))
  await settle(1)
}

async function pickFirstTime() {
  await until(() => queryTestId('booking-times') !== null)
  ;(byTestId('booking-times').querySelector('button') as HTMLButtonElement).click()
  await settle()
}

async function fillIn() {
  await type('booking-name', 'Gina Guest')
  await type('booking-email', 'gina@example.test')
  await type('booking-phone', '01 5136100')
  await type('booking-invoice-name', 'Gina Guest')
  await type('booking-invoice-street', 'Ring 1')
  await type('booking-invoice-postalCode', '1010')
  await type('booking-invoice-city', 'Wien')
  ;(byTestId('booking-form').querySelector('[role="checkbox"]') as HTMLElement).click()
  await settle(1)
}

describe('booking as a guest', () => {
  it('books a free time without an account and shows the link', async () => {
    resetMockAuth({ signedIn: false })
    await mountApp('/book/first-call')
    expect(heading()).toBe('First call')
    await pickFirstTime()
    await fillIn()
    await submit('booking-form')

    expect(text('booking-done')).toContain('We sent you a confirmation by email.')
    expect(byTestId('booking-link').getAttribute('href')).toContain('/appointment?token=')
    const { booking } = mockBookings.bookings.at(-1)!
    expect(booking.name).toBe('Gina Guest')
    expect(booking.answers.map((a) => a.key)).toEqual(['email', 'phone', 'invoice', 'terms'])
  })

  it('says to keep the link when the instance sends no mail', async () => {
    mockBookings.emailEnabled = false
    await mountApp('/book/first-call')
    await pickFirstTime()
    await fillIn()
    await submit('booking-form')
    expect(text('booking-done')).toContain('Please keep the link to your appointment')
  })

  it('explains missing answers and what the api refuses, at the field', async () => {
    await mountApp('/book/first-call', { locale: 'de' })
    await pickFirstTime()
    await submit('booking-form')
    expect(document.querySelectorAll('[data-testid="field-error"]')).toHaveLength(7)
    expect(document.activeElement).toBe(byTestId('booking-name'))

    await fillIn()
    await type('booking-phone', '+43 000 1234')
    await submit('booking-form')
    expect(text('field-error')).toBe('Gib eine gültige Telefonnummer ein.')
    expect(document.activeElement).toBe(byTestId('booking-phone'))
  })

  it('keeps the answers when someone else took the time', async () => {
    await mountApp('/book/first-call')
    await pickFirstTime()
    await fillIn()
    const now = new Date()
    for (let day = 1; day <= 4; day++) {
      const date = new Date(now.getTime() + day * 86_400_000).toISOString().slice(0, 10)
      mockBookings.bookings.push({
        booking: { ...mockBooking, start: `${date}T08:00:00Z` },
        pageId: mockBookingPage.id,
        token: `other-${day}`,
      })
    }
    await submit('booking-form')
    expect(text('booking-taken')).toContain('Someone else just took this time.')
    await pickFirstTime()
    expect((byTestId('booking-name') as HTMLInputElement).value).toBe('Gina Guest')
    await submit('booking-form')
    expect(queryTestId('booking-done')).not.toBeNull()
  })

  it('copies the address to the billing address', async () => {
    await mountApp('/book/first-call')
    await pickFirstTime()
    await type('booking-address-street', 'Ring 1')
    await type('booking-address-city', 'Wien')
    ;[...document.querySelectorAll('button')]
      .find((b) => b.textContent?.includes('Copy from “Address”'))!
      .click()
    await settle(1)
    expect((byTestId('booking-invoice-street') as HTMLInputElement).value).toBe('Ring 1')
    expect((byTestId('booking-invoice-country') as HTMLSelectElement).value).toBe('AT')
  })

  it('says when a page is not available', async () => {
    mockBookings.pages[0]!.page = { ...mockBookingPage, active: false }
    await mountApp('/book/first-call')
    expect(queryTestId('booking-not-found')).not.toBeNull()
  })

  it('shows and cancels the appointment of the link', async () => {
    resetMockAuth({ signedIn: false })
    await mountApp(`/appointment?token=${mockBookingToken}`)
    expect(heading()).toBe('First call')
    await click('appointment-cancel')
    await click('appointment-cancel-confirm')
    expect(text('appointment')).toContain('This appointment is cancelled.')
    expect(queryTestId('appointment-cancel')).toBeNull()

    resetDom()
    await mountApp('/appointment?token=unknown')
    expect(queryTestId('appointment-invalid')).not.toBeNull()
  })
})

describe('embedded booking page', () => {
  it('has no app around it, tells the host page and never leads into the app', async () => {
    const post = vi.fn()
    vi.spyOn(window, 'parent', 'get').mockReturnValue({ postMessage: post } as never)
    const { router } = await mountApp('/embed/book/first-call')
    expect(queryTestId('locale-switcher')).toBeNull()
    await pickFirstTime()
    await fillIn()
    await submit('booking-form')
    expect(post).toHaveBeenCalledWith({ type: 'scal:booked' }, '*')

    await router.push('/calendar')
    expect(router.currentRoute.value.name).toBe('embed-book')
    vi.restoreAllMocks()
  })
})

describe('managing booking pages', () => {
  it('creates a page with buffers and a custom form', async () => {
    const { router } = await mountApp('/booking')
    await click('booking-new')
    await until(() => queryTestId('booking-page-form') !== null)
    await submit('booking-page-form')
    expect(text('field-error')).toBe('This field is required.')

    await type('booking-page-title', 'Consultation')
    await type('booking-page-bufferBefore', '30')
    await type('booking-page-bufferAfter', '60')
    await select('booking-field-new-type', 'select')
    await click('booking-field-add')
    await type('booking-field-1-label', 'What kind?')
    await type('booking-field-1-options', 'Online\nOn site')
    await click('booking-field-1-up')
    await submit('booking-page-form')
    await until(() => router.currentRoute.value.name === 'booking-share')

    const { page } = mockBookings.pages.at(-1)!
    expect(page).toMatchObject({
      calendarId: mockCalendar.id,
      title: 'Consultation',
      bufferBeforeMinutes: 30,
      bufferAfterMinutes: 60,
      minNoticeMinutes: 1440,
    })
    expect(page.fields).toMatchObject([
      { key: 'what_kind', type: 'select', options: ['Online', 'On site'] },
      { key: 'email_address', type: 'email', required: true },
    ])
    expect(text('booking-share-script')).toContain(`data-scal-booking="${page.slug}"`)
  })

  it('changes hours and other calendars, and keeps edits while looking at another tab', async () => {
    await mountApp(`${pagePath}/settings`)
    await click('booking-hours-saturday-add')
    await type('booking-hours-saturday-end-0', '00:00')
    byTestId(`booking-busy-${mockPersonalCalendar.id}`)
      .querySelector<HTMLElement>('[role="checkbox"]')
      ?.click()
    await settle(1)
    await click('tab-share')
    await click('tab-settings')
    await submit('booking-page-form')

    const { page } = mockBookings.pages[0]!
    expect(page.weeklyHours).toContainEqual({ day: 'saturday', start: '09:00', end: '24:00' })
    expect(page.busyCalendarIds).toEqual([mockPersonalCalendar.id])
    expect(byTestId('booking-page-save').hasAttribute('disabled')).toBe(true)
  })

  it('says when the address is taken', async () => {
    mockBookings.pages.push({
      page: { ...mockBookingPage, id: crypto.randomUUID(), slug: 'other' },
      version: 1,
    })
    await mountApp(`${pagePath}/settings`)
    await type('booking-page-slug', 'other')
    await submit('booking-page-form')
    expect(text('field-error')).toBe('This address is taken or not allowed.')
  })

  it('lists appointments with the answers and cancels one', async () => {
    await mountApp(pagePath)
    const item = `booking-${mockBooking.id}`
    expect(text(item)).toContain('Gina Guest')
    expect(text(item)).toContain('1010 Wien Austria')
    expect(byTestId(item).querySelector('a[href="tel:+4315136100"]')).not.toBeNull()
    await click('booking-cancel')
    await click('booking-cancel-confirm')
    expect(text(item)).toContain('Cancelled by you or another manager')
  })

  it('deletes a page after asking', async () => {
    const { router } = await mountApp(`${pagePath}/settings`)
    await click('booking-page-delete')
    await click('booking-page-delete-confirm')
    await until(() => router.currentRoute.value.name === 'booking')
    expect(mockBookings.pages).toHaveLength(0)
    expect(document.body.textContent).toContain('No booking pages yet')
  })
})
