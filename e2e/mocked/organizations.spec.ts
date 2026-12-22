import { expect, test } from '@playwright/test'
import { expectAccessible } from '../support/a11y'
import { groups, organizations } from './fixtures'

test('a new organization subscribes and brings in a group', async ({ page }) => {
  await page.goto('/settings/organizations')
  await page.getByTestId('create-organization').click()
  const dialog = page.getByRole('dialog', { name: 'Create an organization' })
  await expectAccessible(page, 'create organization dialog')
  await dialog.getByLabel('Name').fill('Riverside School')
  await dialog.getByRole('button', { name: 'Create organization' }).click()

  await expect(page.getByRole('heading', { level: 1, name: 'Riverside School' })).toBeVisible()
  await expect(page.getByTestId('billing-plan')).toHaveText('Free')
  await expect(page.getByTestId('organization-needs-team')).toBeVisible()
  await expect(page.getByTestId('checkout-year')).toHaveText('€80 per seat and year')
})

test('groups and members of an organization are managed', async ({ page }) => {
  await page.goto(`/organizations/${organizations.lions}`)
  await expect(page.getByTestId('billing-plan')).toHaveText('Team')

  await page.getByTestId('organization-group-select').click()
  await page.getByRole('option', { name: 'FC Lions' }).click()
  await page.getByTestId('organization-group-add').click()
  await expect(page.getByTestId(`organization-group-${groups.lions}`)).toBeVisible()
  await expect(page.getByTestId('usage-owned_groups')).toHaveText('2 (unlimited)')

  await page.getByTestId('organization-member-select').click()
  await page.getByRole('option', { name: 'Max' }).click()
  await page.getByTestId('organization-member-add').click()
  await expect(page.getByTestId(`organization-member-${groups.max}`)).toBeVisible()

  await page.getByTestId(`organization-group-remove-${groups.lions}`).click()
  await expect(page.getByRole('dialog', { name: 'Take FC Lions out?' })).toBeVisible()
  await expectAccessible(page, 'take group out dialog')
  await page.getByTestId('confirm-submit').click()
  await expect(page.getByTestId(`organization-group-${groups.lions}`)).toHaveCount(0)
})
