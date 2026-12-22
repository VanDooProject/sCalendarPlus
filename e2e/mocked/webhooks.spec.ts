import { expect, test } from '@playwright/test'
import { expectAccessible } from '../support/a11y'

/** Webhooks against the stateful mocks (frontend/packages/api-client/src/mocks/webhooks.ts). */
test('adds a webhook, sends a test message and removes it', async ({ page }) => {
  await page.goto('/settings/webhooks')
  await expect(page.getByTestId('webhooks')).toContainText('Club website')

  await page.getByTestId('webhook-new').click()
  await page.getByTestId('webhook-url').fill('https://hooks.example.org/in')
  await page.getByRole('checkbox', { name: 'FC Lions – Club' }).click()
  await expectAccessible(page, 'add webhook dialog')
  await page.getByTestId('webhook-save').click()
  await expect(page.getByTestId('webhook-secret')).toHaveText(/^whsec_/)
  await expectAccessible(page, 'webhook secret dialog')
  await page.getByTestId('webhook-secret-done').click()
  await expect(page.getByTestId('webhooks')).toContainText('hooks.example.org')

  await page.getByRole('button', { name: 'Deliveries of Club website' }).click()
  await page.getByTestId('webhook-test').click()
  await expect(page.getByTestId('webhook-entries')).toContainText('Test message')
  await expectAccessible(page, 'webhook deliveries dialog')
  await page.keyboard.press('Escape')

  await page.getByRole('button', { name: 'Remove hooks.example.org' }).click()
  await page.getByTestId('webhook-remove-confirm').click()
  await expect(page.getByTestId('webhooks')).not.toContainText('hooks.example.org')
})
