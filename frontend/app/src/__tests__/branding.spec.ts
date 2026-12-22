import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  http,
  mockBilling,
  mockBookingPage,
  mockBookings,
  mockBookingToken,
  mockBrand,
  mockBrands,
  mockOrganization,
  mockOrganizationBrand,
  resetMockAuth,
} from '@scalendarplus/api-client/mocks'
import { defaultBrand, defaultConfig } from '@/config'
import { paletteOf } from '@/lib/brandColor'
import { leaveTo } from '@/lib/leave'
import { useTheme } from '@/composables/theme'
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

vi.mock('@/lib/leave', () => ({ leaveTo: vi.fn() }))

const server = useMockApi()
afterEach(() => {
  resetDom()
  vi.mocked(leaveTo).mockClear()
  history.replaceState(null, '', '/')
})

const root = document.documentElement
const text = (id: string) => byTestId(id).textContent?.replace(/\s+/g, ' ').trim() ?? ''
const usePageBrand = (brand: Partial<typeof mockBrand> = {}) => {
  mockBrands.brands[0] = { ...mockBrand, ...brand }
  mockBookings.pages[0]!.page.brandId = mockBrand.id
}

async function select(id: string, value: string) {
  const control = byTestId(id) as HTMLSelectElement
  control.value = value
  control.dispatchEvent(new Event('change', { bubbles: true }))
  await settle(1)
}

async function choose(file: File) {
  const input = byTestId('brand-logo-file') as HTMLInputElement
  Object.defineProperty(input, 'files', { value: [file], configurable: true })
  input.dispatchEvent(new Event('change'))
  await settle()
}

describe('colors of a brand', () => {
  it('becomes a hue, gray ones a gray palette', () => {
    expect(paletteOf('#ff0000')).toEqual({ hue: 29.2, chroma: 1 })
    expect(paletteOf('#0000FF')).toEqual({ hue: 264.1, chroma: 1 })
    for (const gray of ['#000000', '#808080', '#ffffff']) expect(paletteOf(gray)?.chroma).toBe(0)
    expect(paletteOf('red')).toBeNull()
  })
})

describe('booking pages in a brand', () => {
  it('shows the brand instead of ours, and ours again afterwards', async () => {
    resetMockAuth({ signedIn: false })
    usePageBrand({ theme: 'dark' })
    const { router } = await mountApp('/book/first-call')
    await until(() => queryTestId('booking-page') !== null)
    expect(text('app-title')).toBe('Studio Mia')
    expect(document.title).toBe('Book an appointment · Studio Mia')
    expect(document.body.textContent).not.toContain('sCalendarPlus')
    expect(byTestId('guest-imprint').getAttribute('href')).toBe(mockBrand.imprintUrl)
    expect(queryTestId('powered-by')).toBeNull()
    expect(root.classList.contains('dark')).toBe(true)
    expect(queryTestId('theme-toggle')).toBeNull()
    expect(root.style.getPropertyValue('--scal-brand-hue')).not.toBe(String(defaultBrand.hue))

    await router.push('/login')
    await settle()
    expect(root.style.getPropertyValue('--scal-brand-hue')).toBe(String(defaultBrand.hue))
    expect(root.classList.contains('dark')).toBe(false)
    expect(document.title).toBe('Sign in · sCalendarPlus')
  })

  it('shows no name while it loads', async () => {
    let answer = () => {}
    server.use(
      http.get('/api/v1/public/booking-pages/{slug}', async ({ response }) => {
        await new Promise<void>((resolve) => (answer = resolve))
        return response('default').json({} as never, { status: 404 })
      }),
    )
    await mountApp('/book/first-call')
    expect(document.body.textContent).not.toContain('sCalendarPlus')
    expect(document.title).toBe('Book an appointment')
    answer()
  })

  it('names us on plan Free only', async () => {
    mockBrands.poweredBy = true
    await mountApp('/book/first-call')
    await until(() => queryTestId('booking-page') !== null)
    expect(text('powered-by')).toBe('Powered by sCalendarPlus')
    expect(queryTestId('guest-imprint')).toBeNull()
  })

  it('keeps the brand on the appointment', async () => {
    usePageBrand()
    await mountApp(`/appointment?token=${mockBookingToken}`)
    await until(() => queryTestId('appointment') !== null)
    expect(text('app-title')).toBe('Studio Mia')
  })

  it('is transparent when embedded, and the website decides about light and dark', async () => {
    usePageBrand({ transparentBackground: true, theme: 'dark' })
    history.replaceState(null, '', '/embed/book/first-call?theme=light')
    await mountApp('/embed/book/first-call')
    await until(() => queryTestId('booking-page') !== null)
    expect(root.classList.contains('embed-transparent')).toBe(true)
    expect(document.querySelector('main')!.className).not.toContain('bg-')
    expect(root.classList.contains('dark')).toBe(false)
    resetDom()
    expect(root.classList.contains('embed-transparent')).toBe(false)
  })

  it('is light when transparent, unless the brand or the website says otherwise', async () => {
    const dark = async (theme: 'system' | 'dark', query = '') => {
      usePageBrand({ transparentBackground: true, theme })
      history.replaceState(null, '', `/embed/book/first-call${query}`)
      const { preference } = useTheme()
      preference.value = 'dark'
      await mountApp('/embed/book/first-call')
      await until(() => queryTestId('booking-page') !== null)
      const result = root.classList.contains('dark')
      resetDom()
      preference.value = 'system'
      return result
    }
    expect(await dark('system')).toBe(false)
    expect(await dark('dark')).toBe(true)
    expect(await dark('system', '?theme=dark')).toBe(true)
  })

  it('is chosen in the settings and survives saving the form', async () => {
    await mountApp(`/booking/${mockBookingPage.id}/settings`)
    await until(() => (queryTestId('booking-page-brand')?.children.length ?? 0) > 1)
    await select('booking-page-brand', mockBrand.id)
    await submit('booking-page-form')
    expect(mockBookings.pages[0]!.page.brandId).toBe(mockBrand.id)
  })

  it('offers no brand that is used up', async () => {
    mockBrands.pages = { [mockBrand.id]: 3 }
    await mountApp(`/booking/${mockBookingPage.id}/settings`)
    await until(() => queryTestId('booking-page-brand') !== null)
    expect(byTestId('booking-page-brand').children).toHaveLength(1)
    expect(document.body.textContent).toContain('All your brands are used')
  })
})

describe('managing brands', () => {
  it('creates one with a logo up to the limit', async () => {
    mockBrands.brands = []
    await mountApp('/settings/branding')
    await until(() => queryTestId('brand-new') !== null)
    await click('brand-new')
    await type('brand-color', 'red')
    await submit('brand-form')
    expect(document.querySelectorAll('[data-testid="field-error"]')).toHaveLength(2)

    await type('brand-name', 'Studio Mia')
    await type('brand-color', '#0F766E')
    await choose(new File(['<svg/>'], 'logo.svg', { type: 'image/svg+xml' }))
    expect(text('brand-logo-error')).toContain('PNG or WebP')
    let uploaded = ''
    server.events.on('request:start', ({ request }) => {
      if (request.url.endsWith('/logo')) uploaded = request.headers.get('Content-Type') ?? ''
    })
    await choose(new File(['x'], 'logo.png', { type: 'image/png' }))
    await submit('brand-form')
    await until(() => queryTestId('brand-dialog') === null)

    expect(uploaded).toBe('image/png')
    expect(mockBrands.brands).toMatchObject([
      { name: 'Studio Mia', color: '#0f766e', theme: 'system', imprintUrl: null },
    ])
    expect(mockBrands.brands[0]!.logoUrl).not.toBeNull()
    expect((byTestId('brand-new') as HTMLButtonElement).disabled).toBe(true)
    server.events.removeAllListeners()
  })

  it('changes and deletes one, and says when guests do not see it', async () => {
    mockBrands.active = false
    await mountApp('/settings/branding')
    await until(() => queryTestId('brand-list') !== null)
    expect(text('brand-list')).toContain('1 of 3 booking pages')
    expect(text('branding-inactive')).toContain('Guests do not see your brand yet')

    await click(`brand-edit-${mockBrand.id}`)
    await until(() => (byTestId('brand-name') as HTMLInputElement).value === 'Studio Mia')
    await type('brand-name', 'Studio M')
    await click('brand-logo-remove')
    await submit('brand-form')
    expect(mockBrands.brands[0]).toMatchObject({
      name: 'Studio M',
      logoUrl: null,
      color: '#0f766e',
    })

    await until(() => queryTestId('brand-dialog') === null)
    await click(`brand-delete-${mockBrand.id}`)
    await click('confirm-submit')
    expect(mockBrands.brands.map((b) => b.id)).toEqual([mockOrganizationBrand.id])
  })
})

describe('the add-on', () => {
  const useAddOn = (addOn: Partial<(typeof mockBilling)['branding']>) =>
    server.use(
      http.get('/api/v1/billing/subscription', ({ response }) =>
        response(200).json({ ...mockBilling, branding: { ...mockBilling.branding, ...addOn } }),
      ),
    )
  const open = async (path = '/settings/billing', config = defaultConfig) => {
    await mountApp(path, { config })
    await until(() => queryTestId('branding-addon-size') !== null)
  }

  it('needs a paid plan first', async () => {
    await open('/settings/billing', {
      ...defaultConfig,
      brand: { ...defaultBrand, supportEmail: 'help@example.com' },
    })
    expect(text('branding-needs-plan')).toBe('€10 per month. Available on top of a paid Pro plan.')
    expect(text('branding-addon-size')).toBe('Includes 1 brand with up to 3 booking pages.')
    expect(queryTestId('branding-checkout')).toBeNull()
    expect(byTestId('branding-contact').getAttribute('href')).toBe('mailto:help@example.com')
  })

  it('goes to the checkout and thanks for it', async () => {
    useAddOn({ checkoutAvailable: true })
    await open()
    expect(text('branding-checkout')).toBe('€10 per month')
    await click('branding-checkout')
    expect(leaveTo).toHaveBeenCalledOnce()
    resetDom()

    useAddOn({ active: true, status: 'active', currentPeriodEnd: '2027-03-01T12:00:00Z' })
    await open('/settings/billing?checkout=branding')
    expect(text('billing-returned')).toBe('Own branding is active. Thank you!')
    expect(text('branding-addon-state')).toBe('Active, renews on March 1, 2027.')
  })

  it('has its own size and brands for organizations', async () => {
    await open(`/organizations/${mockOrganization.id}`)
    expect(text('branding-addon-size')).toBe('Includes 5 brands with up to 3 booking pages each.')
    await until(() => queryTestId('brand-list') !== null)
    expect(text('brand-list')).toContain('Lions Association')
    expect(text('brand-list')).not.toContain('Studio Mia')
  })
})
