import { expect, test } from '@playwright/test'
import { expectAccessible } from '../support/a11y'

/** API tokens against the stateful mocks (frontend/packages/api-client/src/mocks/apiTokens.ts). */
test('creates a token, shows it once and revokes it', async ({ page }) => {
  await page.goto('/settings/api-tokens')
  await expect(page.getByTestId('api-tokens')).toContainText('Backup script')
  await expectAccessible(page, 'API tokens')

  await page.getByTestId('api-token-new').click()
  await page.getByTestId('api-token-name').fill('Club website')
  await page.getByTestId('api-token-events').click()
  await page.getByRole('option', { name: 'Read and change' }).click()
  await expectAccessible(page, 'create token dialog')
  await page.getByTestId('api-token-create').click()
  await expect(page.getByTestId('api-token-secret')).toHaveText(/^scal_pat_/)
  await expectAccessible(page, 'token secret dialog')
  await page.getByTestId('api-token-done').click()

  const item = page.getByTestId('api-tokens').getByRole('listitem').filter({ hasText: 'Club website' })
  await expect(item).toContainText('Events: Read and change')
  await page.getByRole('button', { name: 'Revoke Club website' }).click()
  await page.getByTestId('api-token-revoke-confirm').click()
  await expect(item).toHaveCount(0)
})
