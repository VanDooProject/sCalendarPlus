import { expect, test } from '@playwright/test'
import { expectAccessible } from '../support/a11y'
import { calendars, groups } from './fixtures'

/** The history of events, calendars and groups (frontend/packages/api-client/src/mocks/history.ts). */
for (const colorScheme of ['light', 'dark'] as const) {
  test.describe(`${colorScheme} theme`, () => {
    test.use({ colorScheme })

    test('an event shows who changed what', async ({ page }) => {
      await page.goto('/calendar?view=week&date=2026-11-02')
      await page.getByTestId('calendar-event').filter({ hasText: 'Training' }).first().click()
      await page.getByTestId('event-tab-history').click()
      const history = page.getByTestId('history-event')
      await expect(history.getByTestId('history-entry')).toHaveCount(3)
      await expect(history.getByTestId('history-entry').first()).toContainText(
        'Eve: Can view, Everyone in this calendar: Busy only',
      )
      await expectAccessible(page, 'event history')
    })
  })
}

test('calendar and group settings show the history to those who manage them', async ({ page }) => {
  await page.goto(`/calendars/${calendars.lions}/settings`)
  await expect(page.getByTestId('history-calendar').getByTestId('history-entry')).toHaveCount(5)
  await page.goto(`/groups/${groups.lions}/settings`)
  await expect(page.getByTestId('history-group')).toContainText('Role changed')

  await page.goto(`/calendars/${calendars.bookClub}/settings`)
  await expect(page.getByTestId('calendar-settings-readonly')).toBeVisible()
  await expect(page.getByTestId('history-calendar')).toHaveCount(0)
})
