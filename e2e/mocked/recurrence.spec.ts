import { expect, test, type Page } from '@playwright/test'
import { expectAccessible } from '../support/a11y'

/**
 * The recurrence editor (#59) against the stateful series mocks: "Team practice" repeats weekly on
 * Tuesdays, 12 times, since two weeks ago; the occurrence in two weeks is cancelled.
 */
const event = (page: Page, title: string) =>
  page.getByTestId('calendar-event').filter({ hasText: title })

async function pick(page: Page, testid: string, name: string | RegExp) {
  await page.getByTestId(testid).click()
  await page.getByRole('option', { name }).click()
}

async function openNew(page: Page, title: string, date: string, start: string, end: string) {
  await page.getByTestId('calendar-new-event').click()
  await page.getByTestId('event-title').fill(title)
  await page.getByTestId('event-start-date').fill(date)
  await page.getByTestId('event-start-time').fill(start)
  await page.getByTestId('event-end-date').fill(date)
  await page.getByTestId('event-end-time').fill(end)
}

async function openEdit(page: Page, title: string) {
  await event(page, title).first().click()
  await page.getByTestId('event-details-edit').click()
}

test('creates a series with a custom rule', async ({ page }) => {
  await page.goto('/calendar?view=month&date=2032-06-01')
  await openNew(page, 'Yoga', '2032-06-01', '09:00', '10:00')
  await expect(page.getByTestId('event-repeat')).toHaveText('Does not repeat')
  await pick(page, 'event-repeat', 'Custom…')
  await expect(page.getByTestId('event-repeat-TU')).toBeChecked()
  await expect(page.getByTestId('event-repeat-TU')).toBeDisabled()
  await page.getByText('Thu', { exact: true }).last().click()
  await expectAccessible(page, 'recurrence editor')

  await page.getByTestId('event-repeat-interval').fill('0')
  await page.getByTestId('event-save').click()
  await expect(page.getByTestId('event-dialog')).toContainText(
    'Enter a whole number from 1 to 1000.',
  )
  await page.getByTestId('event-repeat-interval').fill('2')
  await pick(page, 'event-repeat-end', 'After a number of times')
  await page.getByTestId('event-repeat-count').fill('3')
  await expect(page.getByTestId('event-rule')).toHaveText('Every 2 weeks on Tue, Thu, 3 times')
  await page.getByTestId('event-save').click()
  await expect(page.getByTestId('event-dialog')).toBeHidden()
  await expect(event(page, 'Yoga')).toHaveCount(3)
  for (const date of ['2032-06-01', '2032-06-03', '2032-06-15']) {
    await expect(page.locator(`[data-date="${date}"]`).filter({ hasText: 'Yoga' })).toHaveCount(1)
  }

  await event(page, 'Yoga').first().click()
  await expect(page.getByTestId('event-details-when')).toContainText(
    'Every 2 weeks on Tue, Thu, 3 times',
  )
})

test('makes a single event repeat and stops it again', async ({ page }) => {
  await page.goto('/calendar?view=week')
  await openEdit(page, 'Dentist')
  await pick(page, 'event-repeat', 'Daily')
  await page.getByTestId('event-save').click()
  await expect(page.getByTestId('event-dialog')).toBeHidden()
  await expect(event(page, 'Dentist')).toHaveCount(4) // Thursday to Sunday

  await openEdit(page, 'Dentist')
  await pick(page, 'event-repeat', 'Does not repeat')
  await page.getByTestId('event-save').click()
  // A changed rule cannot apply to one event only.
  await expect(page.getByTestId('event-scope-this')).toHaveCount(0)
  await page.getByTestId('event-scope-all').check()
  await page.getByTestId('event-save').click()
  await expect(page.getByTestId('event-dialog')).toBeHidden()
  await expect(event(page, 'Dentist')).toHaveCount(1)
})

test('edits this and the following events', async ({ page }) => {
  await page.goto('/calendar?view=week')
  await openEdit(page, 'Team practice')
  await page.getByTestId('event-title').fill('Winter practice')
  await pick(page, 'event-repeat', 'Custom…')
  await page.getByText('Thu', { exact: true }).last().click()
  await page.getByTestId('event-save').click()
  await expect(page.getByTestId('event-scope').getByRole('radio')).toHaveCount(2)
  await expect(page.getByTestId('event-scope-following')).toBeChecked()
  await page.getByTestId('event-save').click()
  await expect(page.getByTestId('event-dialog')).toBeHidden()
  await expect(event(page, 'Winter practice')).toHaveCount(2)
  await expect(event(page, 'Team practice')).toHaveCount(0)

  // Two of the twelve events stay in the earlier series.
  await event(page, 'Winter practice').first().click()
  await expect(page.getByTestId('event-details-when')).toContainText('Weekly on Tue, Thu, 10 times')
  await page.keyboard.press('Escape')
  await page.getByTestId('calendar-prev').click()
  await expect(event(page, 'Team practice')).toHaveCount(1)
  await expect(event(page, 'Winter practice')).toHaveCount(0)
})

test('warns about single changes a new rule drops', async ({ page }) => {
  await page.goto('/calendar?view=week')
  await openEdit(page, 'Team practice')
  await pick(page, 'event-repeat', 'Custom…')
  await pick(page, 'event-repeat-unit', 'months')
  await page.getByTestId('event-save').click()
  await page.getByTestId('event-scope-all').check()
  await page.getByTestId('event-save').click()
  await expect(page.getByTestId('event-dropped')).toContainText('no longer fit the series')
  await page.getByTestId('event-warnings-close').click()
  await expect(page.getByTestId('event-dialog')).toBeHidden()
})

test('does not offer "this and following" where the clocks change', async ({ page }) => {
  await page.goto('/calendar?view=month&date=2032-03-01')
  await openNew(page, 'Backup window', '2032-03-21', '02:30', '02:45')
  await pick(page, 'event-repeat', 'Weekly on Sunday')
  await page.getByTestId('event-save').click()
  await expect(page.getByTestId('event-dialog')).toBeHidden()

  const on = (date: string) =>
    page
      .locator(`[data-date="${date}"]`)
      .getByTestId('calendar-event')
      .filter({ hasText: 'Backup' })
  for (const [date, following] of [
    ['2032-03-28', 0], // 02:30 does not exist: shifted to 03:30
    ['2032-04-04', 1],
  ] as const) {
    await on(date).click()
    await page.getByTestId('event-details-edit').click()
    await page.getByTestId('event-title').fill('Backup')
    await page.getByTestId('event-save').click()
    await expect(page.getByTestId('event-scope-all')).toBeVisible()
    await expect(page.getByTestId('event-scope-following')).toHaveCount(following)
    await page.keyboard.press('Escape')
    await expect(page.getByTestId('event-dialog')).toBeHidden()
  }
})

test('deletes this and the following events', async ({ page }) => {
  await page.goto('/calendar?view=week')
  await openEdit(page, 'Team practice')
  await page.getByTestId('event-delete').click()
  await page.getByTestId('event-delete-following').click()
  await expect(page.getByTestId('event-dialog')).toBeHidden()
  await expect(event(page, 'Team practice')).toHaveCount(0)
  await page.getByTestId('calendar-next').click()
  await expect(event(page, 'Lunch with Max')).toHaveCount(0)
  await expect(event(page, 'Team practice')).toHaveCount(0)
  await page.getByTestId('calendar-today').click()
  await page.getByTestId('calendar-prev').click()
  await expect(event(page, 'Team practice')).toHaveCount(1)
})

test.describe('on a phone, in German', () => {
  test.use({ viewport: { width: 360, height: 740 }, locale: 'de-DE' })

  test('the custom editor fits the width', async ({ page }) => {
    await page.goto('/calendar')
    await page.getByTestId('calendar-new-event').click()
    await pick(page, 'event-repeat', 'Benutzerdefiniert…')
    const box = page.getByTestId('event-repeat-custom')
    await expect(box).toBeVisible()
    expect(await box.evaluate((el) => el.scrollWidth - el.clientWidth)).toBeLessThanOrEqual(0)
    await expect(page.getByTestId('event-rule')).toContainText('Wöchentlich am')
  })
})
