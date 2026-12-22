import { afterEach, describe, expect, it } from 'vitest'
import {
  mockAbuseReport,
  mockAdmin,
  mockAdminOrganization,
  mockPageAbuseReport,
  mockReportableUrl,
  mockSpammer,
  mockSuspendedUser,
  resetMockAuth,
} from '@scalendarplus/api-client/mocks'
import { byTestId, click, mountApp, queryTestId, resetDom, submit, type, until } from './app'
import { useMockApi } from './msw'

useMockApi()
afterEach(resetDom)

const text = (id: string) => byTestId(id).textContent?.replace(/\s+/g, ' ').trim() ?? ''
const asAdmin = () => resetMockAuth({ user: { isAdmin: true, twoFactorEnabled: true } })

async function adminPage(path: string, list: string) {
  asAdmin()
  const app = await mountApp(path)
  await until(() => queryTestId(list) !== null)
  return app
}

describe('access to the admin console', () => {
  it('is not offered to users and answers like an unknown page', async () => {
    await mountApp('/admin')
    await until(() => queryTestId('admin-not-found') !== null)
    expect(queryTestId('nav-admin')).toBeNull()
    expect(queryTestId('admin-overview')).toBeNull()
  })

  it('sends admins without two-factor authentication to the security settings', async () => {
    resetMockAuth({ user: { isAdmin: true } })
    await mountApp('/admin')
    await until(() => queryTestId('admin-two-factor') !== null)
    expect(byTestId('admin-two-factor').querySelector('a')?.getAttribute('href')).toBe(
      '/settings/security',
    )
    expect(queryTestId('tab-admin-users')).toBeNull()
  })
})

describe('accounts', () => {
  it('searches, and suspends with a reason', async () => {
    await adminPage('/admin', 'admin-users')
    expect(queryTestId('nav-admin')).not.toBeNull()
    expect(text('admin-count-suspendedUsers')).toBe('1')

    await type('admin-user-search', 'sam@')
    await until(() => !text('admin-users').includes('Tom'))
    await click(`admin-user-${mockSpammer.id}`)
    await until(() => queryTestId('admin-user-facts') !== null)
    await submit('admin-user-form')
    expect(queryTestId('field-error')).not.toBeNull()
    expect(mockAdmin.users.find((u) => u.id === mockSpammer.id)?.suspendedAt).toBeNull()

    await type('admin-suspend-reason', ' Spam ')
    await submit('admin-user-form')
    await until(() => queryTestId('admin-user-dialog') === null)
    expect(mockAdmin.users.find((u) => u.id === mockSpammer.id)?.suspensionReason).toBe('Spam')
    await until(() => text('admin-count-suspendedUsers') === '2')
  })

  it('lifts a suspension without asking for a reason', async () => {
    await adminPage('/admin/users', 'admin-users')
    await click(`admin-user-${mockSuspendedUser.id}`)
    await until(() => queryTestId('admin-user-suspended') !== null)
    expect(text('admin-user-suspended')).toContain('Spam calendars')
    await submit('admin-user-form')
    await until(() => queryTestId('admin-user-dialog') === null)
    expect(mockAdmin.users.find((u) => u.id === mockSuspendedUser.id)?.suspendedAt).toBeNull()
  })
})

describe('plans given by hand', () => {
  it('gives a user Pro until a day, and takes it back', async () => {
    await adminPage('/admin', 'admin-users')
    await click(`admin-user-${mockSpammer.id}`)
    await until(() => queryTestId('plan-grants') !== null)
    expect(queryTestId('plan-grant-active')).toBeNull()
    await click('plan-grant-edit')
    await type('plan-grant-ends-at', '2099-12-31')
    await type('plan-grant-note', ' Invoice 17 ')
    await submit('plan-grant-form')
    await until(() => queryTestId('plan-grant-active') !== null)
    expect(text('plan-grant-active')).toBe('Pro is given until Dec 31, 2099.Invoice 17')
    const [grant] = mockAdmin.planGrants[mockSpammer.id] ?? []
    expect(new Date(grant?.endsAt ?? '').getTime()).toBe(
      new Date(2099, 11, 31, 23, 59, 59).getTime(),
    )
    await until(() => text('admin-user-facts').startsWith('Planpro'))

    await click('plan-grant-revoke')
    await until(() => queryTestId('plan-grant-active') === null)
    expect(mockAdmin.planGrants[mockSpammer.id]?.map((g) => g.active)).toEqual([false])
  })

  it('gives a reseller own branding in a custom size, apart from the plan', async () => {
    await adminPage('/admin', 'admin-users')
    await click(`admin-user-${mockSpammer.id}`)
    await until(() => queryTestId('branding-grants') !== null)
    await click('branding-grant-edit')
    await type('branding-grant-maxBrands', '20')
    await submit('branding-grant-form')
    await until(() => queryTestId('branding-grant-active') !== null)
    expect(text('branding-grant-active')).toBe(
      'Own branding is given without an end date.Brands: 20. Booking pages per brand: as in the plan.',
    )
    expect(queryTestId('plan-grant-active')).toBeNull()
    expect(mockAdmin.planGrants[mockSpammer.id]).toMatchObject([
      { addOn: 'branding', maxBrands: 20, maxPagesPerBrand: null },
    ])
  })

  it('gives an organization Team without an end', async () => {
    await adminPage('/admin/organizations', 'admin-organizations')
    await click(`admin-organization-${mockAdminOrganization.id}`)
    await until(() => queryTestId('plan-grants') !== null)
    await click('plan-grant-edit')
    await submit('plan-grant-form')
    await until(() => queryTestId('plan-grant-active') !== null)
    expect(text('plan-grant-active')).toBe('Team is given without an end date.')
    expect(mockAdmin.planGrants[mockAdminOrganization.id]?.[0]?.plan).toBe('team')
  })

  it('offers nothing while a subscription is paid', async () => {
    asAdmin()
    mockAdmin.subscribed = [mockSpammer.id]
    await mountApp('/admin/users')
    await until(() => queryTestId('admin-users') !== null)
    await click(`admin-user-${mockSpammer.id}`)
    await until(() => queryTestId('plan-grants') !== null)
    expect(text('plan-grants')).toContain('Pays with a subscription.')
    expect(queryTestId('plan-grant-edit')).toBeNull()
  })
})

describe('reports', () => {
  it('needs a note to take a link down and closes every report about it, but no other', async () => {
    await adminPage('/admin/reports', 'admin-reports')
    expect(text('admin-reports')).toContain('Phishing or fraud: Win a phone')
    await click(`admin-takedown-${mockAbuseReport.id}`)
    await submit('admin-report-form')
    expect(queryTestId('field-error')).not.toBeNull()

    await type('admin-report-note', 'Fake bank')
    await submit('admin-report-form')
    await until(() => queryTestId(`admin-report-${mockAbuseReport.id}`) === null)
    expect(mockAdmin.reports.map((r) => r.resolution)).toEqual(['taken_down', 'taken_down', null])
  })

  it('shows a reported booking page with its address and says what a takedown does', async () => {
    await adminPage('/admin/reports', 'admin-reports')
    const report = byTestId(`admin-report-${mockPageAbuseReport.id}`)
    expect(report.textContent).toContain('Collect your prize')
    expect(report.textContent).toContain('Booking page of the calendar Prizes')
    expect(report.querySelector('a')?.href).toBe(mockPageAbuseReport.bookingPage?.url)

    await click(`admin-takedown-${mockPageAbuseReport.id}`)
    expect(text('admin-report-dialog')).toContain('Take the booking page down?')
    await type('admin-report-note', 'Card numbers')
    await submit('admin-report-form')
    await until(() => queryTestId(`admin-report-${mockPageAbuseReport.id}`) === null)
    expect(mockAdmin.reports.map((r) => r.resolution)).toEqual([null, null, 'taken_down'])
  })

  it('dismisses without a note', async () => {
    await adminPage('/admin/reports', 'admin-reports')
    await click(`admin-dismiss-${mockAbuseReport.id}`)
    await submit('admin-report-form')
    await until(() => queryTestId(`admin-report-${mockAbuseReport.id}`) === null)
    expect(mockAdmin.reports.map((r) => r.resolution)).toEqual(['dismissed', null, null])
  })
})

it('switches features, but not those the deployment sets', async () => {
  await adminPage('/admin/features', 'admin-features')
  expect(queryTestId('feature-toggle-ics_import')).toBeNull()
  expect(text('feature-state-ics_import')).toContain('set by the deployment')
  await click('feature-toggle-sign_up')
  await until(() => text('feature-state-sign_up').startsWith('Off'))
  expect(mockAdmin.features[0]?.enabled).toBe(false)
})

it('takes reports without an account', async () => {
  resetMockAuth({ signedIn: false })
  await mountApp(
    '/report-abuse#url=https%3A%2F%2Fapp.example.test%2Fembed%2Fcalendar%3Flang%3Dde%23other',
  )
  await until(() => queryTestId('abuse-form') !== null)
  expect((byTestId('abuse-url') as HTMLInputElement).value).toBe(
    'https://app.example.test/embed/calendar?lang=de#other',
  )
  await submit('abuse-form')
  expect(text('form-error')).toBe(
    'There is no active shared calendar or booking page with this address.',
  )

  await type('abuse-url', mockReportableUrl)
  await submit('abuse-form')
  await until(() => queryTestId('abuse-done') !== null)
})
