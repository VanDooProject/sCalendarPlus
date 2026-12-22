import { expect, test } from '@playwright/test'
import { approvals, calendars, groups, webImports } from './fixtures'

/** Web page imports and approvals against the MSW mocks (see `webImports` in ./fixtures). */

test('set up an import with a group as approver', async ({ page }) => {
  await page.goto(`/calendars/${calendars.mia}/settings`)
  await expect(page.getByTestId('imports-empty')).toBeVisible()
  await page.goto(`/calendars/${calendars.lions}/settings`)
  await page.getByTestId('import-add').click()
  const dialog = page.getByRole('dialog', { name: 'Import a web page' })
  await dialog.getByLabel('Web page').fill('https://club.example.test/events')
  await dialog.getByTestId('approver-add').click()
  await page.getByRole('option', { name: 'FC Lions' }).click()
  await dialog.getByTestId(`approver-role-${groups.lions}`).click()
  await page.getByRole('option', { name: 'Admin and above' }).click()
  await dialog.getByTestId('approver-add').click()
  await page.getByRole('option', { name: 'Max' }).click()
  await expect(dialog.getByTestId(`approver-${groups.max}`)).toBeVisible()

  await expect(dialog.getByTestId('import-submit')).toBeDisabled()
  await dialog.getByLabel('I may import this page').click()
  await dialog.getByTestId('import-submit').click()
  await expect(page.getByTestId('toast')).toContainText('Import added.')
  await expect(page.getByTestId('imports')).toContainText('club.example.test')
})

test('from the import to its waiting entries: correct, accept, reject', async ({ page }) => {
  await page.goto(`/calendars/${calendars.lions}/settings`)
  await page.getByTestId('import-pending').click()
  await expect(page).toHaveURL(new RegExp(`/approvals\\?source=${webImports.fixtures}$`))
  await expect(page.getByRole('heading', { level: 1, name: 'Approvals' })).toBeVisible()
  await expect(page.getByTestId('approvals-count')).toContainText('3')

  await page.getByRole('button', { name: 'Edit Lions – Tigers' }).click()
  const dialog = page.getByRole('dialog', { name: 'Correct the entry' })
  await dialog.getByLabel('Title').fill('Lions – Tigers (derby)')
  await dialog.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByTestId(`approval-${approvals.created}`)).toContainText('derby')

  await page.getByRole('button', { name: 'Accept Lions – Tigers (derby)' }).click()
  await expect(page.getByTestId(`approval-${approvals.created}`)).toHaveCount(0)
  await expect(page.getByTestId('approvals-count')).toContainText('2')

  await page.getByLabel('Select all').click()
  await page.getByTestId('approvals-reject-selected').click()
  await expect(page.getByTestId('approvals-empty')).toBeVisible()
  await expect(page.getByTestId('approvals-count')).toHaveCount(0)
})
