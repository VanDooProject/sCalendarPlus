import { expect, test } from '@playwright/test'

test('the calendar apps guide is linked from the footer', async ({ page }) => {
  await page.goto('/calendar')
  await page.getByTestId('help-link').click()
  await expect(page.getByRole('heading', { level: 1, name: 'Calendar apps' })).toBeVisible()
  for (const app of ['Apple Calendar', 'Google Calendar', 'Outlook', 'Thunderbird']) {
    await expect(page.getByRole('heading', { level: 2, name: new RegExp(app) })).toBeVisible()
  }
})
