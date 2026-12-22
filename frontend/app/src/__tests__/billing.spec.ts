import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  http,
  mockAuth,
  mockBilling,
  mockEntitlements,
  mockFrozenCalendar,
  mockPersonalCalendar,
} from '@scalenderplus/api-client/mocks'
import { leaveTo } from '@/lib/leave'
import { byTestId, click, mountApp, queryTestId, resetDom, settle, until } from './app'
import { useMockApi } from './msw'

vi.mock('@/lib/leave', () => ({ leaveTo: vi.fn() }))

const server = useMockApi()

beforeEach(() => vi.mocked(leaveTo).mockClear())
afterEach(() => {
  vi.useRealTimers()
  resetDom()
})

const text = (id: string) => byTestId(id).textContent?.replace(/\s+/g, ' ').trim() ?? ''

type Billing = typeof mockBilling
type Entitlements = typeof mockEntitlements

const subscription: NonNullable<Billing['subscription']> = {
  plan: 'pro',
  interval: 'year',
  status: 'active',
  seats: 1,
  currentPeriodEnd: '2027-03-01T12:00:00Z',
  cancelAt: null,
}

function useBillingState(billing: Partial<Billing>, entitlements: Partial<Entitlements> = {}) {
  server.use(
    http.get('/api/v1/billing/subscription', ({ response }) =>
      response(200).json({ ...mockBilling, ...billing }),
    ),
    http.get('/api/v1/me/entitlements', ({ response }) =>
      response(200).json({ ...mockEntitlements, ...entitlements }),
    ),
  )
}

async function openBilling(path = '/settings/billing', locale: 'en' | 'de' = 'en') {
  const app = await mountApp(path, { locale })
  await until(() => queryTestId('billing-plan') !== null)
  return app
}

describe('billing page', () => {
  it('shows a plan given without a subscription and offers no checkout', async () => {
    useBillingState(
      { checkoutAvailable: false, grant: { plan: 'pro', endsAt: '2027-03-01T12:00:00Z' } },
      { trialEndsAt: null },
    )
    await openBilling()
    expect(text('billing-plan')).toBe('Pro')
    expect(text('billing-plan-text')).toContain('without a subscription until March 1, 2027')
    expect(queryTestId('billing-upgrade')).toBeNull()
    expect(queryTestId('billing-unavailable')).toBeNull()
  })

  it('shows the trial, the prices and the usage', async () => {
    await openBilling()
    expect(text('billing-plan')).toBe('Pro (trial)')
    expect(text('billing-plan-text')).toContain('December 30, 2026')
    expect(text('checkout-month')).toBe('€12 per month')
    expect(text('checkout-year')).toBe('€120 per year')
    expect(queryTestId('billing-portal')).toBeNull()

    expect(text('usage-owned_calendars')).toBe('4 of 30')
    expect(text('usage-owned_groups')).toBe('1 of 10')
    expect(text('usage-events_with_overrides')).toBe('12 (unlimited)')
    expect(text('usage-creators')).toContain('Tom Trainer3')
    expect(text('usage-editors')).toBe('9 of 25')
    expect(text('usage-readers')).toContain('6 people')
    expect(text('usage-members')).toBe('14 of 150')
    expect(text('billing-usage')).toContain('Members: FC Lions')
  })

  it('goes to the checkout of the chosen interval', async () => {
    const bodies: unknown[] = []
    server.use(
      http.post('/api/v1/billing/checkout-session', async ({ request, response }) => {
        bodies.push(await request.json())
        return response(200).json({ url: 'https://pay.example.test/checkout' })
      }),
    )
    await openBilling()
    await click('checkout-month')
    expect(bodies).toEqual([{ interval: 'month' }])
    expect(leaveTo).toHaveBeenCalledWith('https://pay.example.test/checkout')
  })

  it('asks for a confirmed address before the checkout', async () => {
    mockAuth.user = { ...mockAuth.user, emailVerified: false }
    await openBilling()
    expect((byTestId('checkout-year') as HTMLButtonElement).disabled).toBe(true)
    expect(text('billing-upgrade')).toContain('Confirm your email address first')
  })

  it('shows a paid subscription and opens the portal', async () => {
    useBillingState(
      { subscription, checkoutAvailable: false, portalAvailable: true },
      { trialEndsAt: null },
    )
    await openBilling()
    expect(text('billing-plan')).toBe('Pro')
    expect(text('billing-plan-text')).toBe('Billed yearly, renews on March 1, 2027.')
    expect(queryTestId('billing-upgrade')).toBeNull()
    expect(queryTestId('billing-unavailable')).toBeNull()
    await click('billing-portal')
    expect(leaveTo).toHaveBeenCalledOnce()
  })

  it('warns about a failed payment and names the end of a cancelled subscription', async () => {
    useBillingState(
      {
        subscription: { ...subscription, status: 'past_due', cancelAt: '2027-03-01T12:00:00Z' },
        checkoutAvailable: false,
        portalAvailable: true,
      },
      { trialEndsAt: null },
    )
    await openBilling()
    expect(queryTestId('billing-past-due')).not.toBeNull()
    expect(text('billing-plan-text')).toContain('Pro ends on March 1, 2027')
  })

  it('offers a new checkout after the subscription has ended', async () => {
    useBillingState(
      { subscription: { ...subscription, status: 'canceled' }, portalAvailable: true },
      { plan: 'free', trialEndsAt: null },
    )
    await openBilling()
    expect(text('billing-plan')).toBe('Free')
    expect(text('billing-plan-text')).toBe('Free of charge, for as long as you like.')
    expect(queryTestId('checkout-year')).not.toBeNull()
  })

  it('lets the owner choose what stays active after a downgrade', async () => {
    const bodies: unknown[] = []
    useBillingState(
      {},
      {
        plan: 'free',
        trialEndsAt: null,
        limits: { ...mockEntitlements.limits, ownedCalendars: 2, ownedGroups: 1 },
        usage: { ...mockEntitlements.usage, ownedCalendars: 3 },
      },
    )
    server.use(
      http.put('/api/v1/me/active-calendars', async ({ request, response }) => {
        bodies.push(await request.json())
        return response(204).empty()
      }),
    )
    await openBilling()
    expect(queryTestId('over-owned_groups')).toBeNull()
    await click('choose-owned_calendars')
    // The mock user's calendars: the group's, their own and the frozen one; not those shared with them.
    const boxes = () => [
      ...byTestId('choose-active-dialog').querySelectorAll<HTMLButtonElement>('[role=checkbox]'),
    ]
    expect(boxes().map((box) => box.getAttribute('aria-checked'))).toEqual([
      'true',
      'true',
      'false',
    ])
    expect(boxes()[2]!.disabled).toBe(true)

    boxes()[0]!.click()
    await settle()
    expect(text('choose-active-count')).toBe('1 of 2 chosen')
    boxes()[2]!.click()
    await settle()
    await click('choose-active-save')
    expect(bodies).toEqual([{ calendarIds: [mockPersonalCalendar.id, mockFrozenCalendar.id] }])
    expect(queryTestId('choose-active-dialog')).toBeNull()
    expect(text('toast')).toContain('Choice saved.')
  })

  it('has no checkout without a payment provider', async () => {
    useBillingState({ checkoutAvailable: false })
    await openBilling()
    expect(queryTestId('billing-upgrade')).toBeNull()
    expect(text('billing-unavailable')).toContain('coming soon')
  })

  it('waits after the checkout until the subscription has arrived', async () => {
    let calls = 0
    server.use(
      http.get('/api/v1/billing/subscription', ({ response }) => {
        calls++
        return response(200).json(
          calls < 3 ? mockBilling : { ...mockBilling, subscription, checkoutAvailable: false },
        )
      }),
    )
    const { router } = await openBilling('/settings/billing?checkout=success')
    expect(router.currentRoute.value.fullPath).toBe('/settings/billing')
    expect(text('billing-returned')).toContain('Waiting for the payment')
    await until(() => text('billing-returned').includes('Pro is active'), 8000)
  }, 10_000)

  it('says that a cancelled checkout cost nothing', async () => {
    await openBilling('/settings/billing?checkout=cancelled')
    expect(text('billing-returned')).toContain('Nothing was charged')
  })

  it('does not exist on self-hosted instances', async () => {
    let calls = 0
    server.use(
      http.get('/api/v1/me/entitlements', ({ response }) =>
        response(200).json({ ...mockEntitlements, plan: 'selfhost', trialEndsAt: null }),
      ),
      http.get('/api/v1/billing/subscription', ({ response }) => {
        calls++
        return response(200).json(mockBilling)
      }),
    )
    const { router } = await mountApp('/settings/billing')
    await until(() => router.currentRoute.value.name === 'settings-profile')
    await settle()
    expect(queryTestId('tab-billing')).toBeNull()
    expect(calls).toBe(0)
  })

  it('speaks German', async () => {
    await openBilling('/settings/billing', 'de')
    expect(text('billing-plan')).toBe('Pro (Testphase)')
    expect(text('checkout-year')).toMatch(/^120\s€ pro Jahr$/)
  })
})
