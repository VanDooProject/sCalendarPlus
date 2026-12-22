import { expect, test } from '@playwright/test'
import { expectAccessible } from '../support/a11y'
import {
  booking,
  calendars,
  embedTokens,
  groups,
  mock,
  organizations,
  startSignedOut,
  useBookingBrand,
  workshop,
} from './fixtures'

const signedOutPages = [
  ['login', '/login', 'Sign in'],
  ['register', '/register', 'Create your account'],
  ['forgot password', '/forgot-password', 'Reset your password'],
  [
    'reset password',
    `/reset-password?userId=${mock.userId}&token=${mock.linkToken}`,
    'Choose a new password',
  ],
  [
    'verify email',
    `/verify-email?userId=${mock.userId}&token=${mock.linkToken}`,
    'Email address confirmed',
  ],
  ['embedded calendar', `/embed/calendar#${embedTokens.read}`, 'FC Lions – Club'],
  [
    'embedded calendar agenda',
    `/embed/calendar?view=agenda#${embedTokens.read}`,
    'FC Lions – Club',
  ],
  ['embedded calendar (revoked)', '/embed/calendar#x', 'This calendar is not available'],
  ['invite (signed out)', `/invite?token=${groups.inviteToken}`, 'Join Choir'],
  ['booking page', `/book/${booking.slug}`, 'First call'],
  ['embedded booking page', `/embed/book/${booking.slug}`, 'First call'],
  ['registration page', `/book/${workshop.slug}`, 'Pottery workshop'],
  ['registration for a date', `/book/${workshop.slug}?date=${workshop.full}`, 'Pottery workshop'],
  ['registration', `/appointment?token=${workshop.token}`, 'Pottery workshop'],
  ['appointment', `/appointment?token=${booking.token}`, 'First call'],
  ['imprint', '/legal/imprint', 'Imprint'],
  ['privacy policy', '/legal/privacy', 'Privacy policy'],
] as const

const signedInPages = [
  ['calendar', '/calendar', 'Calendar'],
  ['calendar month', '/calendar?view=month', 'Calendar'],
  ['calendar agenda', '/calendar?view=agenda', 'Calendar'],
  ['approvals', '/approvals', 'Approvals'],
  ['groups', '/groups', 'Groups'],
  ['profile', '/settings/profile', 'Settings'],
  ['security', '/settings/security', 'Settings'],
  ['billing', '/settings/billing', 'Settings'],
  ['branding', '/settings/branding', 'Settings'],
  ['calendar feeds', '/settings/feeds', 'Settings'],
  ['notifications', '/settings/notifications', 'Settings'],
  ['webhooks', '/settings/webhooks', 'Settings'],
  ['organizations', '/settings/organizations', 'Settings'],
  ['organization', `/organizations/${organizations.lions}`, 'Lions Association'],
  ['group members', `/groups/${groups.lions}/members`, 'FC Lions'],
  ['group availability', `/groups/${groups.lions}/availability`, 'FC Lions'],
  ['group invites', `/groups/${groups.lions}/invites`, 'FC Lions'],
  ['group settings', `/groups/${groups.lions}/settings`, 'FC Lions'],
  ['invite (signed in)', `/invite?token=${groups.inviteToken}`, 'Join Choir'],
  ['calendar settings', `/calendars/${calendars.lions}/settings`, 'FC Lions – Club: settings'],
  ['frozen calendar settings', `/calendars/${calendars.frozen}/settings`, 'Old team: settings'],
  ['booking pages', '/booking', 'Booking'],
  ['new booking page', '/booking/new', 'New booking page'],
  ['booking appointments', `/booking/${booking.pageId}/appointments`, 'First call'],
  ['booking form builder', `/booking/${booking.pageId}/form`, 'First call'],
  ['booking settings', `/booking/${booking.pageId}/settings`, 'First call'],
  ['booking link and website', `/booking/${booking.pageId}/share`, 'First call'],
  ['dates for registration', `/booking/${workshop.pageId}/dates`, 'Pottery workshop'],
  ['registrations', `/booking/${workshop.pageId}/appointments`, 'Pottery workshop'],
  ['registration settings', `/booking/${workshop.pageId}/settings`, 'Pottery workshop'],
  ['calendar apps help', '/help/calendar-apps', 'Calendar apps'],
] as const

for (const scheme of ['light', 'dark'] as const) {
  test.describe(`${scheme} theme`, () => {
    test.use({ colorScheme: scheme })

    for (const [name, path, heading] of signedOutPages) {
      test(`${name} has no serious a11y violations`, async ({ page }) => {
        await startSignedOut(page)
        await page.goto(path)
        await expect(page.getByRole('heading', { level: 1, name: heading })).toBeVisible()
        await expectAccessible(page, name)
      })
    }

    for (const [name, path, heading] of signedInPages) {
      test(`${name} has no serious a11y violations`, async ({ page }) => {
        await page.goto(path)
        await expect(page.getByRole('heading', { level: 1, name: heading })).toBeVisible()
        await expectAccessible(page, name)
      })
    }

    test('the dialog to add a date has no serious a11y violations', async ({ page }) => {
      await page.goto(`/booking/${workshop.pageId}/dates`)
      await page.getByTestId('booking-date-new').click()
      await page.getByTestId('booking-date-repeat').selectOption({ label: 'Every week' })
      await page.getByTestId('booking-date-save').click()
      await expect(page.getByTestId('field-error').first()).toBeVisible()
      await expectAccessible(page, 'add date')
    })

    test('login with errors and the 2FA step have no serious a11y violations', async ({ page }) => {
      await startSignedOut(page)
      await page.goto('/login')
      await page.getByRole('button', { name: 'Sign in' }).click()
      await expect(page.getByTestId('field-error').first()).toBeVisible()
      await expectAccessible(page, 'login with errors')

      await page.getByLabel('Email address').fill(mock.twoFactorEmail)
      await page.getByLabel('Password', { exact: true }).fill(mock.password)
      await page.getByRole('button', { name: 'Sign in' }).click()
      await expect(page.getByLabel('Authentication code')).toBeVisible()
      await expectAccessible(page, '2FA step')
    })

    test('the booking form with errors has no serious a11y violations', async ({ page }) => {
      await page.goto(`/book/${booking.slug}`)
      await page.getByTestId('booking-times').getByRole('button').first().click()
      await page.getByRole('button', { name: 'Book appointment' }).click()
      await expect(page.getByTestId('field-error').first()).toBeVisible()
      await expectAccessible(page, 'booking form with errors')
    })

    test('branded booking pages and the brand dialog have no serious a11y violations', async ({
      page,
    }) => {
      await useBookingBrand(page)
      for (const path of ['/book/', '/embed/book/']) {
        await page.goto(path + booking.slug)
        await expect(page.getByTestId('guest-imprint')).toBeVisible()
        await expectAccessible(page, `branded ${path}`)
      }
      await page.goto('/settings/branding')
      await page.getByTestId('brand-list').getByRole('button', { name: 'Edit' }).click()
      await expect(page.getByTestId('brand-name')).toHaveValue('Studio Mia')
      await expectAccessible(page, 'brand dialog')
    })

    test('the open form builder has no serious a11y violations', async ({ page }) => {
      await page.goto(`/booking/${booking.pageId}/form`)
      await page.getByTestId('booking-fields-fold').click()
      await page.getByTestId('booking-form-language-de').click()
      await page.getByTestId('booking-field-0-hide').click()
      await page.getByTestId('booking-preview-check').click()
      await expect(page.getByTestId('field-error').first()).toBeVisible()
      await expectAccessible(page, 'open form builder')
      await page.getByTestId('booking-field-1-more').click()
      await expect(page.getByRole('menu')).toBeVisible()
      await expectAccessible(page, 'field menu')
    })

    test('group dialogs and menus have no serious a11y violations', async ({ page }) => {
      await page.goto('/groups')
      await page.getByRole('button', { name: 'New group' }).click()
      await expect(page.getByRole('dialog', { name: 'Create a group' })).toBeVisible()
      await expectAccessible(page, 'create group dialog')
      await page.keyboard.press('Escape')

      await page.goto(`/groups/${groups.lions}/members`)
      await page.getByRole('button', { name: 'Actions for Max' }).click()
      await expect(page.getByRole('menu')).toBeVisible()
      await expectAccessible(page, 'member menu')
      await page.getByRole('menuitem', { name: 'Remove from group' }).click()
      await expect(page.getByRole('dialog', { name: 'Remove Max?' })).toBeVisible()
      await expectAccessible(page, 'remove member dialog')
    })

    test('calendar dialogs have no serious a11y violations', async ({ page }) => {
      await page.goto(`/calendars/${calendars.lions}/settings`)
      await page.getByRole('button', { name: 'Share', exact: true }).click()
      await expect(page.getByRole('dialog', { name: 'Share the calendar' })).toBeVisible()
      await expectAccessible(page, 'add grant dialog')
      await page.keyboard.press('Escape')
      await page.getByRole('button', { name: 'Subscribe to calendar' }).click()
      await page.getByLabel('Calendar address').fill('https://example.org/team.ics')
      await page.getByRole('button', { name: 'Check address' }).click()
      await expect(page.getByTestId('ics-subscription-preview')).toBeVisible()
      await expectAccessible(page, 'subscribe dialog')
      await page.keyboard.press('Escape')
      await page.getByTestId('sidebar-new-calendar').click()
      await expect(page.getByRole('dialog', { name: 'New calendar' })).toBeVisible()
      await expectAccessible(page, 'create calendar dialog')
    })

    test('import and approval dialogs have no serious a11y violations', async ({ page }) => {
      await page.goto(`/calendars/${calendars.lions}/settings`)
      await page.getByTestId('import-edit').click()
      await expect(page.getByRole('dialog', { name: 'Edit the import' })).toBeVisible()
      await expect(page.getByTestId(`approver-role-${groups.lions}`)).toBeVisible()
      await expectAccessible(page, 'import dialog')
      await page.goto('/approvals')
      await page.getByRole('button', { name: 'Edit Lions – Tigers' }).click()
      await expect(page.getByRole('dialog', { name: 'Correct the entry' })).toBeVisible()
      await expectAccessible(page, 'approval edit dialog')
    })

    test('2FA setup and open menus have no serious a11y violations', async ({ page }) => {
      await page.goto('/settings/security')
      await page.getByRole('button', { name: 'Set up two-factor authentication' }).click()
      await expect(page.getByTestId('qr-code')).toBeVisible()
      await expectAccessible(page, '2FA setup')

      await page.getByTestId('user-menu-trigger').click()
      await expect(page.getByRole('menu')).toBeVisible()
      await expectAccessible(page, 'user menu')
    })
  })
}
