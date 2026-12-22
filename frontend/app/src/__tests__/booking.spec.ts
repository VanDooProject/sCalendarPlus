import { afterEach, describe, expect, it, vi } from 'vitest'
import { http, HttpResponse } from 'msw'
import {
  mockBooking,
  mockBookingPage,
  mockBookings,
  mockBookingToken,
  mockCalendar,
  mockPersonalCalendar,
  mockRemoteCalendar,
  resetMockAuth,
} from '@scalendarplus/api-client/mocks'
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

const server = useMockApi()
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

const reportHref = `${location.origin}/report-abuse#url=${encodeURIComponent(`${location.origin}/book/first-call`)}`

describe('a reported page', () => {
  it.each(['/book/first-call', '/embed/book/first-call', `/appointment?token=${mockBookingToken}`])(
    'can be reported from %s',
    async (path) => {
      resetMockAuth({ signedIn: false })
      await mountApp(path)
      await until(() => queryTestId('guest-report') !== null)
      expect(byTestId('guest-report').getAttribute('href')).toBe(reportHref)
    },
  )

  it('is gone for guests after a takedown, and its managers learn why', async () => {
    mockBookings.pages[0]!.page.takenDownAt = '2026-10-16T08:00:00Z'
    await mountApp(`${pagePath}/share`)
    await until(() => queryTestId('booking-page-taken-down') !== null)
    expect(text('booking-page-taken-down')).toContain("can't be switched on again")
    expect(document.body.textContent).toContain('Taken down')
    expect(document.querySelector('a[href$="/book/first-call"]')).toBeNull()

    resetDom()
    await mountApp('/book/first-call')
    await settle()
    expect(queryTestId('booking-page')).toBeNull()
    expect(queryTestId('guest-report')).toBeNull()
  })
})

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

describe('flows and languages of the guest form', () => {
  it('asks the fields of the chosen answer only', async () => {
    await mountApp('/book/first-call')
    await pickFirstTime()
    expect(queryTestId('booking-company')).toBeNull()
    expect(document.body.textContent).not.toContain('Who sent you?')
    await fillIn()
    await select('booking-topic', 'sponsoring')
    await submit('booking-form')
    expect(document.activeElement).toBe(byTestId('booking-company'))
    await type('booking-company', 'Acme')
    await submit('booking-form')
    const answers = mockBookings.bookings.at(-1)!.booking.answers
    expect(answers.map((a) => a.text)).toEqual(expect.arrayContaining(['Sponsoring', 'Acme']))
  })

  it('uploads files while the form is filled in, and the host downloads them', async () => {
    const plan = { key: 'plan', type: 'file', label: 'Plan', required: true, hidden: false }
    mockBookings.pages[0]!.page = { ...mockBookingPage, fields: [plan] }
    await mountApp('/book/first-call')
    await pickFirstTime()
    await type('booking-name', 'Gina Guest')
    expect(text('booking-privacy')).toContain('Uploaded files are deleted 14 days after')
    await submit('booking-form')
    expect(text('booking-form')).toContain('This field is required.')

    const pickFiles = async (...files: File[]) => {
      const input = byTestId('booking-plan') as HTMLInputElement
      Object.defineProperty(input, 'files', { value: files, configurable: true })
      Object.defineProperty(input, 'value', { value: '', writable: true, configurable: true })
      input.dispatchEvent(new Event('change'))
      await until(() => !input.disabled)
    }
    const pdf = (name: string, size = 10) =>
      new File([new Uint8Array(size)], name, { type: 'application/pdf' })
    await pickFiles(pdf('a.pdf'), new File(['x'], 'b.exe'), pdf('big.pdf', 5 * 1024 * 1024 + 1))
    // The test environment loses the names of uploaded files.
    expect(byTestId('booking-plan-files').children).toHaveLength(1)
    expect(text('booking-form')).toContain('b.exe is not a PDF, JPEG, PNG or WebP file.')
    expect(text('booking-form')).toContain('big.pdf is larger than 5 MB.')
    await pickFiles(pdf('c.pdf'))
    await click('booking-plan-remove-0')
    await submit('booking-form')
    const { booking } = mockBookings.bookings.at(-1)!
    expect(mockBookings.uploads).toHaveLength(2)
    expect(booking.answers[0]!.files!.map((f) => f.id)).toEqual([mockBookings.uploads[1]!.token])

    resetMockAuth({ signedIn: true })
    booking.answers[0]!.files!.push({ id: 'old', name: 'old.pdf', size: 1, available: false })
    await mountApp(`${pagePath}/appointments`)
    await until(() => queryTestId('booking-file') !== null)
    expect(byTestId('booking-file').getAttribute('href')).toBe(
      `/api/v1${pagePath.replace('booking', 'booking-pages')}/bookings/${booking.id}/files/${booking.answers[0]!.files![0]!.id}`,
    )
    expect(text('booking-list')).toContain('old.pdf · deleted')
  })

  it('speaks the language of the guest', async () => {
    await mountApp('/book/first-call', { locale: 'de' })
    expect(heading()).toBe('Erstgespräch')
    await pickFirstTime()
    expect(text('booking-form')).toContain('Worum geht es?')
    expect(text('booking-topic')).toContain('Mitgliedschaft')
  })
})

describe('embedded booking page', () => {
  it('has no app around it, tells the host page and never leads into the app', async () => {
    const post = vi.fn()
    vi.spyOn(window, 'parent', 'get').mockReturnValue({ postMessage: post } as never)
    const requests: string[] = []
    server.events.on('request:start', ({ request }) => {
      requests.push(new URL(request.url).pathname)
    })
    const { router } = await mountApp('/embed/book/first-call')
    expect(queryTestId('locale-switcher')).toBeNull()
    await pickFirstTime()
    await fillIn()
    await submit('booking-form')
    expect(post).toHaveBeenCalledWith({ type: 'scal:booked' }, '*')
    // Nothing asks who the guest is: that would be a 401 on every website with the form.
    expect(requests.length).toBeGreaterThan(0)
    expect(requests).not.toContain('/api/v1/me')
    server.events.removeAllListeners()

    await router.push('/calendar')
    expect(router.currentRoute.value.name).toBe('embed-book')
    vi.restoreAllMocks()
  })
})

describe('the form builder', () => {
  const formPath = `${pagePath}/form`
  const saved = () => mockBookings.pages[0]!.page.fields
  const labels = () =>
    [
      ...byTestId('booking-fields').querySelectorAll(
        '[aria-expanded][aria-controls], [data-testid$="-toggle"]',
      ),
    ].map((b) =>
      b
        .querySelector('.font-medium')!
        .textContent!.replace(/\s*\*$/, '')
        .trim(),
    )
  const key = async (id: string, name: string) => {
    byTestId(id).focus()
    byTestId(id).dispatchEvent(new KeyboardEvent('keydown', { key: name, bubbles: true }))
    await settle(1)
  }

  it('starts folded; fields fold, hide and move', async () => {
    await mountApp(formPath)
    expect(labels().slice(0, 3)).toEqual(['Email', 'Phone', 'What is it about?'])
    expect(queryTestId('booking-field-0-label')).toBeNull()
    await click('booking-field-0-toggle')
    expect(queryTestId('booking-field-0-label')).not.toBeNull()

    await key('booking-field-0-drag', 'ArrowDown')
    expect(labels().slice(0, 2)).toEqual(['Phone', 'Email'])
    expect(document.activeElement).toBe(byTestId('booking-field-1-drag'))
    expect(text('booking-fields-status')).toContain('position 2 of 9')
    // It stays unfolded where it went.
    expect(queryTestId('booking-field-1-label')).not.toBeNull()

    expect(text('booking-preview')).toContain('Phone')
    await click('booking-field-0-hide')
    expect(text('booking-preview')).not.toContain('Phone')
    await submit('booking-form-editor')
    expect(saved().slice(0, 2)).toMatchObject([
      { key: 'phone', hidden: true },
      { key: 'email', hidden: false },
    ])
  })

  it('says at once when moving a field breaks its flow, and does not save that', async () => {
    await mountApp(formPath)
    await key('booking-field-3-drag', 'ArrowUp')
    await click('booking-field-2-toggle')
    expect(text('booking-field-2')).toContain('must come after the choice it depends on')
    await submit('booking-form-editor')
    expect(saved()[2]!.key).toBe('topic')
  })

  it('previews unsaved changes, follows the flow and checks answers without sending', async () => {
    await mountApp(formPath)
    const preview = () => text('booking-preview')
    // The billing address has a company of its own.
    const companies = () => preview().split('Company').length - 1
    const count = mockBookings.bookings.length
    expect(companies()).toBe(1)
    const topic = [...byTestId('booking-preview').querySelectorAll('select')].find((s) =>
      s.textContent?.includes('Sponsoring'),
    )!
    topic.value = [...topic.options].find((o) => o.text === 'Sponsoring')!.value
    topic.dispatchEvent(new Event('change', { bubbles: true }))
    await settle(1)
    expect(companies()).toBe(2)

    await click('booking-field-3-toggle')
    await type('booking-field-3-label', 'Employer')
    expect(preview()).toContain('Employer')
    await submit('booking-preview')
    expect(preview()).toContain('This field is required.')
    expect(mockBookings.bookings).toHaveLength(count)
  })

  it('writes texts per language and previews them', async () => {
    await mountApp(formPath)
    await click('booking-form-language-de')
    await click('booking-field-0-toggle')
    await type('booking-field-0-label', 'Mailadresse')
    expect(text('booking-preview')).toContain('Mailadresse')
    await submit('booking-form-editor')
    expect(saved()[0]).toMatchObject({
      key: 'email',
      label: 'Email',
      translations: { de: { label: 'Mailadresse' } },
    })
  })
})

describe('managing booking pages', () => {
  it('creates a page with buffers and goes on to its form', async () => {
    const { router } = await mountApp('/booking')
    await click('booking-new')
    await until(() => queryTestId('booking-page-form') !== null)
    await submit('booking-page-form')
    expect(text('field-error')).toBe('This field is required.')

    await type('booking-page-title', 'Consultation')
    await type('booking-page-bufferBefore', '30')
    await type('booking-page-bufferAfter', '60')
    await submit('booking-page-form')
    await until(() => router.currentRoute.value.name === 'booking-form')

    const { page } = mockBookings.pages.at(-1)!
    expect(page).toMatchObject({
      calendarId: mockCalendar.id,
      title: 'Consultation',
      bufferBeforeMinutes: 30,
      bufferAfterMinutes: 60,
      minNoticeMinutes: 1440,
    })
    expect(page.fields).toMatchObject([
      {
        type: 'email',
        label: 'Email address',
        required: true,
        translations: { de: { label: 'E-Mail-Adresse' } },
      },
    ])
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

  it('shows and reads times on the clock of the user', async () => {
    resetMockAuth({ user: { timeFormat: '12h' } })
    await mountApp(`${pagePath}/settings`)
    await click('booking-hours-saturday-add')
    const end = byTestId('booking-hours-saturday-end-0') as HTMLInputElement
    expect(end.value).toMatch(/^5:00\sPM$/)
    end.value = '12 am'
    end.dispatchEvent(new Event('input', { bubbles: true }))
    end.dispatchEvent(new Event('change', { bubbles: true }))
    await settle(1)
    await submit('booking-page-form')
    expect(mockBookings.pages[0]!.page.weeklyHours).toContainEqual({
      day: 'saturday',
      start: '09:00',
      end: '24:00',
    })

    resetMockAuth({ user: { timeFormat: '24h' } })
    await mountApp(pagePath)
    expect(text(`booking-${mockBooking.id}`)).toMatch(/\d{2}:\d{2}/)
    expect(text(`booking-${mockBooking.id}`)).not.toMatch(/[AP]M/)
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
    mockBookings.pages.length = 1
    const { router } = await mountApp(`${pagePath}/settings`)
    await click('booking-page-delete')
    await click('booking-page-delete-confirm')
    await until(() => router.currentRoute.value.name === 'booking')
    expect(mockBookings.pages).toHaveLength(0)
    expect(document.body.textContent).toContain('No booking pages yet')
  })
})

describe('appointments only in a remote calendar', () => {
  const remotePage = (remoteCalendarId: string | null = mockRemoteCalendar.id) => {
    Object.assign(mockBookings.pages[0]!.page, { remoteOnly: true, remoteCalendarId })
    if (remoteCalendarId) mockBookings.remoteCalendars = [mockRemoteCalendar]
  }
  const remoteBooking = () =>
    Object.assign(mockBookings.bookings[0]!.booking, {
      remoteOnly: true,
      name: '',
      email: null,
      answers: [],
    })

  it('offers the choice only with a connected calendar and saves it', async () => {
    await mountApp(`${pagePath}/settings`)
    await until(() => queryTestId('booking-page-form') !== null)
    expect(queryTestId('booking-page-storage')).toBeNull()
    await until(() => queryTestId('booking-storage-connect') !== null)
    resetDom()

    mockBookings.remoteCalendars = [mockRemoteCalendar]
    await mountApp(`${pagePath}/settings`)
    await until(() => queryTestId('booking-page-storage') !== null)
    await select('booking-page-storage', mockRemoteCalendar.id)
    await submit('booking-page-form')
    expect(mockBookings.pages[0]!.page).toMatchObject({
      remoteOnly: true,
      remoteCalendarId: mockRemoteCalendar.id,
    })
  })

  it('offers an upgrade when the plan has no remote-only pages', async () => {
    mockBookings.remoteCalendars = [mockRemoteCalendar]
    server.use(
      http.put('*/api/v1/booking-pages/:id', () =>
        HttpResponse.json(
          {
            status: 402,
            code: 'plan_limit_reached',
            limit: { key: 'remote_booking_pages', max: 0, used: 0 },
            plan: 'free',
            trialEndsAt: null,
          },
          { status: 402, headers: { 'content-type': 'application/problem+json' } },
        ),
      ),
    )
    await mountApp(`${pagePath}/settings`)
    await until(() => queryTestId('booking-page-storage') !== null)
    await select('booking-page-storage', mockRemoteCalendar.id)
    await submit('booking-page-form')
    await until(() => queryTestId('paywall-dialog') !== null)
    expect(text('paywall-dialog')).toContain("Remote-only booking pages aren't included")
    expect(text('booking-page-form')).toContain('Store them here')
  })

  it('stays remote-only when other settings of a disconnected page are saved', async () => {
    remotePage(null)
    await mountApp(`${pagePath}/settings`)
    expect(text('booking-storage-warning')).toContain('nothing can be booked')
    await type('booking-page-title', 'New title')
    await submit('booking-page-form')
    expect(mockBookings.pages[0]!.page).toMatchObject({
      title: 'New title',
      remoteOnly: true,
      remoteCalendarId: null,
    })
  })

  it('tells guests that no times can be loaded, or that nothing was booked', async () => {
    resetMockAuth({ signedIn: false })
    remotePage()
    await mountApp('/book/first-call')
    await pickFirstTime()
    expect(text('booking-privacy')).toContain('calendar on another server')
    await fillIn()
    mockBookings.remoteDown = true
    await submit('booking-form')
    expect(text('booking-form')).toContain('Nothing was booked')
    expect((byTestId('booking-name') as HTMLInputElement).value).toBe('Gina Guest')
    expect(mockBookings.bookings.filter((b) => b.pageId === mockBookingPage.id)).toHaveLength(1)
    resetDom()

    await mountApp('/book/first-call')
    await until(() => text('slot-picker').includes('cannot be reached'))
  })

  it('shows guests the appointment as booked while the calendar does not answer', async () => {
    resetMockAuth({ signedIn: false })
    remotePage()
    remoteBooking()
    mockBookings.remoteDown = true
    await mountApp(`/appointment?token=${mockBookingToken}`)
    expect(text('appointment-stale')).toContain('may have been changed')
    expect(queryTestId('appointment-cancel')).not.toBeNull()
  })

  it('sends guests to the host once the calendar is disconnected', async () => {
    resetMockAuth({ signedIn: false })
    remotePage(null)
    remoteBooking()
    await mountApp(`/appointment?token=${mockBookingToken}`)
    expect(text('appointment-stale')).toContain('contact the host')
    expect(queryTestId('appointment-cancel')).toBeNull()
  })

  it('lists such appointments without the data of the guest', async () => {
    remotePage()
    remoteBooking()
    await mountApp(pagePath)
    expect(text(`booking-${mockBooking.id}`)).toContain('Appointment in the remote calendar')
    expect(text('booking-remote-note')).toContain('only in the remote calendar')
    await click('booking-cancel')
    expect(text('booking-cancel-dialog')).toContain('The guest is not told')
    expect(queryTestId('booking-customer')).toBeNull()
    await click('booking-delete')
    expect(text('booking-delete-dialog')).toContain('deleted from the remote calendar')
  })
})

describe('data of guests', () => {
  it('tells guests before booking who keeps what and for how long', async () => {
    resetMockAuth({ signedIn: false })
    await mountApp('/book/first-call')
    await pickFirstTime()
    const notice = text('booking-privacy')
    expect(notice).toContain('Responsible: FC Lions, office@fc-lions.example.')
    expect(notice).toContain('deleted 90 days after the appointment')
    expect(notice).toContain('your IP address is stored for 90 days')
    expect(notice).not.toContain("host's calendar")
    expect(byTestId('booking-privacy').querySelector('a')?.href).toBe(
      'https://fc-lions.example/privacy',
    )
  })

  it('changes period and notice, and refuses a link that is none', async () => {
    await mountApp(`${pagePath}/settings`)
    await type('booking-page-guestDataDays', '30')
    await type('booking-page-privacyUrl', 'javascript:alert(1)')
    await submit('booking-page-form')
    expect(text('field-error')).toBe('Enter a full address starting with https://.')
    await type('booking-page-privacyUrl', '')
    await submit('booking-page-form')
    expect(mockBookings.pages[0]!.page).toMatchObject({
      guestDataDays: 30,
      privacyUrl: null,
      nameInEvent: false,
    })
  })

  it('exempts current customers from deletion', async () => {
    await mountApp(pagePath)
    const item = `booking-${mockBooking.id}`
    expect(text(item)).toContain('Data is deleted on May 31, 2099.')
    byTestId('booking-customer').querySelector<HTMLElement>('[role="checkbox"]')!.click()
    await until(() => text(item).includes('Data is kept until you remove this mark.'))
    expect(mockBookings.bookings[0]!.booking.customer).toBe(true)
  })

  it('deletes everything of a guest after asking', async () => {
    mockBookings.bookings.push({
      booking: { ...mockBooking, id: crypto.randomUUID() },
      pageId: mockBookingPage.id,
      token: 'other',
    })
    await mountApp(pagePath)
    await click('booking-delete')
    expect(text('booking-delete-dialog')).toContain('has not taken place yet')
    byTestId('booking-delete-all').querySelector<HTMLElement>('[role="checkbox"]')!.click()
    await click('booking-delete-confirm')
    await until(() => document.body.textContent!.includes('No appointments yet'))
    expect(mockBookings.bookings.filter((b) => b.pageId === mockBookingPage.id)).toHaveLength(0)
  })
})
