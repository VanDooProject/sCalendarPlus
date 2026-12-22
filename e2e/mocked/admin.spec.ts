import { expect, test } from '@playwright/test'
import { expectAccessible } from '../support/a11y'
import { startAsAdmin, startSignedOut } from './fixtures'

/**
 * The admin console and the public report form against the stateful MSW mocks
 * (frontend/packages/api-client/src/mocks/admin.ts).
 */
for (const scheme of ['light', 'dark'] as const) {
  test.describe(`${scheme} theme`, () => {
    test.use({ colorScheme: scheme })

    test('an admin takes a reported link down and suspends its creator', async ({ page }) => {
      await startAsAdmin(page)
      await page.goto('/admin')
      await expect(page.getByRole('heading', { level: 1, name: 'Administration' })).toBeVisible()
      await expect(page.getByTestId('admin-users')).toContainText('sam@example.test')
      await expectAccessible(page, 'admin accounts')

      await page.getByRole('link', { name: 'Features' }).click()
      await page.getByRole('button', { name: 'Turn off: Sign-up' }).click()
      await expect(page.getByRole('button', { name: 'Turn on: Sign-up' })).toBeVisible()
      await expectAccessible(page, 'admin features')

      await page.getByRole('link', { name: 'Reports' }).click()
      await expect(page.getByTestId('admin-reports')).toContainText('Win a phone')
      await expectAccessible(page, 'admin reports')
      await page.getByRole('button', { name: 'Take down' }).first().click()
      const dialog = page.getByRole('dialog', {
        name: 'Take the share link down?',
      })
      await dialog.getByLabel('Note').fill('Phishing')
      await expectAccessible(page, 'takedown dialog')
      await dialog.getByRole('button', { name: 'Take down' }).click()
      await expect(page.getByTestId('admin-reports')).not.toContainText('Win a phone')

      await expect(page.getByTestId('admin-reports')).toContainText('Collect your prize')
      await page.getByRole('button', { name: 'Take down' }).click()
      const pageDialog = page.getByRole('dialog', { name: 'Take the booking page down?' })
      await pageDialog.getByLabel('Note').fill('Phishing')
      await expectAccessible(page, 'takedown dialog of a booking page')
      await pageDialog.getByRole('button', { name: 'Take down' }).click()
      await expect(page.getByTestId('admin-reports-empty')).toBeVisible()

      await page.getByLabel('Show resolved reports').click()
      await page.getByRole('button', { name: 'Account of Sam' }).first().click()
      const user = page.getByRole('dialog', { name: 'Sam' })
      await user.getByLabel('Reason for the suspension').fill('Phishing')
      await expectAccessible(page, 'account dialog')
      await user.getByRole('button', { name: 'Suspend' }).click()
      await expect(page.getByTestId('admin-count-suspendedUsers')).toHaveText('2')
    })

    test('an admin gives an organization its plan by hand', async ({ page }) => {
      await startAsAdmin(page)
      await page.goto('/admin/organizations')
      await expect(page.getByTestId('admin-organizations')).toContainText('Lions Association')
      await expectAccessible(page, 'admin organizations')
      await page.getByRole('button', { name: 'Details of Lions Association' }).click()
      const dialog = page.getByRole('dialog', { name: 'Lions Association' })
      await dialog.getByRole('button', { name: 'Give Team' }).click()
      await dialog.getByLabel('Note').fill('Invoice 17')
      await expectAccessible(page, 'giving a plan')
      await dialog.getByRole('button', { name: 'Save' }).click()
      await expect(dialog.getByTestId('plan-grant-active')).toContainText('Invoice 17')
      await dialog.getByRole('button', { name: 'Take back' }).click()
      await expect(dialog.getByRole('button', { name: 'Give Team' })).toBeVisible()
    })

    test('the report form is open to everybody', async ({ page }) => {
      await startSignedOut(page)
      await page.goto('/login')
      await page.getByRole('link', { name: 'Report a calendar or booking page' }).click()
      await expect(page.getByLabel('Address of the calendar or booking page')).toBeVisible()
      await expectAccessible(page, 'report form')
      await page
        .getByLabel('Address of the calendar or booking page')
        .fill('https://app.example.test/ical/v1/s/mockReportable.ics')
      await page.getByRole('button', { name: 'Send report' }).click()
      await expect(page.getByRole('heading', { name: 'Report sent' })).toBeVisible()
    })
  })
}
