import { expect, test, type Page } from '@playwright/test'
import { expectAccessible } from '../support/a11y'

/** Search, categories and the category filter against the stateful MSW event mocks. */
const event = (page: Page, title: string) =>
  page.getByTestId('calendar-event').filter({ hasText: title })

test('searches with "/" and opens a result', async ({ page }) => {
  await page.goto('/groups')
  await expect(page.getByRole('heading', { level: 1, name: 'Groups' })).toBeVisible()
  await page.keyboard.press('/')
  await expect(page.getByTestId('event-search-input')).toBeFocused()
  await page.getByTestId('event-search-input').fill('hauptstrasse')
  const results = page.getByTestId('event-search-results')
  await expect(results.getByRole('listitem')).toHaveCount(1)
  await expectAccessible(page, 'search dialog')
  await results.getByRole('button', { name: /Dentist/ }).click()
  await expect(page.getByTestId('event-details')).toContainText('Dr. Weber, Hauptstraße 12')
  await expect(page).toHaveURL(/\/calendar\?date=/)
})

test('adds a category and filters by it', async ({ page }) => {
  await page.goto('/calendar?view=week')
  await page.getByTestId('category-filter').getByRole('button', { name: 'sport' }).click()
  await expect(event(page, 'League match')).toBeVisible()
  await expect(event(page, 'Dentist')).toHaveCount(0)
  await expectAccessible(page, 'filtered calendar')
  await page.getByTestId('category-filter-clear').click()

  await event(page, 'Dentist').click()
  await page.getByTestId('event-details-edit').click()
  await page.getByTestId('event-category-input').fill('Health')
  await page.getByTestId('event-category-input').press('Enter')
  await expect(page.getByTestId('event-categories')).toContainText('Health')
  await expectAccessible(page, 'event dialog with categories')
  await page.getByTestId('event-save').click()
  await expect(page.getByTestId('event-dialog')).toBeHidden()

  await page.getByTestId('category-filter').getByRole('button', { name: 'Health' }).click()
  await expect(page.getByTestId('calendar-filtered')).toContainText('Only events in: Health')
  await expect(event(page, 'Lunch with Max')).toHaveCount(0)
  await expect(event(page, 'Dentist')).toBeVisible()
  await page.getByTestId('calendar-filter-clear').click()
  await expect(event(page, 'Lunch with Max')).toBeVisible()
})

test('categories of a series cannot be changed for one event only', async ({ page }) => {
  await page.goto('/calendar?view=week')
  await event(page, 'Team practice').click()
  await page.getByTestId('event-details-edit').click()
  await page.getByTestId('event-category-input').fill('sport')
  await page.getByTestId('event-save').click()
  await expect(page.getByTestId('event-scope-following')).toBeChecked()
  await expect(page.getByTestId('event-scope-this')).toHaveCount(0)
  await page.getByTestId('event-scope-all').check()
  await page.getByTestId('event-save').click()
  await expect(page.getByTestId('event-dialog')).toBeHidden()
  await event(page, 'Team practice').click()
  await expect(page.getByTestId('event-details-categories')).toHaveText('sport')
})
