import { expect, test } from '@playwright/test'
import { expectAccessible } from '../support/a11y'

/** English with the 24-hour clock: the profile setting reaches the calendar and the event dialogs. */
test('shows English times on the 24-hour clock', async ({ page }) => {
  await page.goto('/calendar?view=week')
  const calendar = page.getByTestId('calendar-page')
  const lunch = page.getByTestId('calendar-event').filter({ hasText: 'Lunch with Max' }).first()
  await expect(lunch).toContainText(/PM/)

  // Navigate inside the app: a reload would reset the mocked profile.
  await page.getByTestId('user-menu-trigger').click()
  await page.getByRole('menuitem', { name: 'Profile' }).click()
  await page.getByTestId('profile-time-format').click()
  await page.getByRole('option', { name: '24-hour (14:30)' }).click()
  await expectAccessible(page, 'profile with time format')
  await page.getByTestId('profile-save').click()
  await expect(page.getByTestId('toast')).toContainText('Profile saved.')

  await page.goBack()
  await expect(lunch).toContainText(/\d{2}:\d{2}/)
  await expect(calendar).toContainText('14:00')
  await expect(calendar).not.toContainText(/\d\s?[ap]m\b/i)

  await lunch.click()
  await expect(page.getByTestId('event-details')).not.toContainText(/\d\s?[AP]M/)
  await page.getByTestId('event-details-edit').click()
  await expect(page.getByTestId('event-start-time')).toHaveValue(/^\d{2}:\d{2}$/)
  await page.getByTestId('event-end-time').fill('2215')
  await page.getByTestId('event-end-time').press('Tab')
  await expect(page.getByTestId('event-end-time')).toHaveValue('22:15')
  await expectAccessible(page, 'event dialog with 24-hour times')
  await page.getByTestId('event-save').click()
  await expect(page.getByTestId('event-dialog')).toBeHidden()
  await expect(lunch).toContainText('22:15')
})
