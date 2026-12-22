import { expect, test } from '@playwright/test'
import { expectAccessible } from '../support/a11y'

/** The bell and the email settings, against the MSW mocks (api-client/src/mocks/notifications.ts). */
test('shows unread notifications and opens one', async ({ page }) => {
  await page.goto('/groups')
  const bell = page.getByTestId('notifications-trigger')
  await expect(bell).toHaveAccessibleName('Notifications, 1 unread')
  await bell.click()
  await expectAccessible(page, 'notification menu')
  await page.getByRole('menuitem', { name: /Reminder: Training/ }).click()
  await expect(page).toHaveURL(/\/calendar\?view=day&date=2026-11-02/)
  await expect(bell).toHaveAccessibleName('Notifications')
})

test('marks everything as read and turns off emails of a type', async ({ page }) => {
  await page.goto('/settings/notifications')
  await page.getByTestId('notifications-trigger').click()
  await page.getByTestId('notifications-read-all').click()
  await expect(page.getByTestId('notifications-unread')).toHaveCount(0)
  await page.keyboard.press('Escape')

  const email = page
    .getByRole('group', { name: 'Event reminders' })
    .getByRole('checkbox', { name: 'Email' })
  await expect(email).toBeChecked()
  await expectAccessible(page, 'notification settings')
  await email.click()
  await expect(page.getByTestId('toast').getByText('Notifications saved.')).toBeVisible()
  await expect(email).not.toBeChecked()
})

test('turns on the weekly summary', async ({ page }) => {
  await page.goto('/settings/notifications')
  await page.getByTestId('digest').click()
  await page.getByRole('option', { name: 'Every Monday' }).click()
  await expect(page.getByTestId('toast').getByText('Notifications saved.')).toBeVisible()
  await expect(page.getByTestId('digest')).toHaveText('Every Monday')
})
