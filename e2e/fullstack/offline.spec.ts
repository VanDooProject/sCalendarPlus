import { expect, test } from '@playwright/test'
import { linkTo, waitForEmail } from './mailpit'

const password = 'e2e correct horse battery'
const unsafe = { 'X-Requested-With': 'scal' }

// M8: the agenda of the next 14 days opens without a connection (service worker + stored agenda),
// and a sign-out deletes it.
test('the next 14 days are readable offline after "Keep me signed in"', async ({
  page,
  context,
}) => {
  const email = `e2e-offline-${Date.now()}@example.test`
  const registered = await page.request.post('/api/v1/auth/register', {
    headers: unsafe,
    data: { email, password, displayName: 'Olga', locale: 'en', timeZone: 'Europe/Berlin' },
  })
  expect(registered.ok()).toBeTruthy()
  const mail = await waitForEmail(page.request, email, /confirm your email/i)
  await page.goto(linkTo(mail, '/verify-email'))
  await expect(page.getByRole('heading', { name: 'Email address confirmed' })).toBeVisible()

  await page.goto('/login')
  await page.getByLabel('Email address').fill(email)
  await page.getByLabel('Password', { exact: true }).fill(password)
  await page.getByLabel('Keep me signed in').click()
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByTestId('calendar-page')).toBeVisible()

  const calendar = await page.request.post('/api/v1/calendars', {
    headers: unsafe,
    data: { name: 'Olga', defaultTimeZone: 'Europe/Berlin' },
  })
  expect(calendar.ok()).toBeTruthy()
  const calendarId = (await calendar.json()).id
  const day = (offset: number) =>
    new Date(Date.now() + offset * 86_400_000).toISOString().slice(0, 10)
  for (const [title, offset] of [
    ['Swimming', 12],
    ['Too far away', 16],
  ] as const) {
    const created = await page.request.post('/api/v1/events', {
      headers: unsafe,
      data: {
        calendarId,
        title,
        start: { dateTime: `${day(offset)}T10:00:00`, timeZone: 'Europe/Berlin' },
        end: { dateTime: `${day(offset)}T11:00:00`, timeZone: 'Europe/Berlin' },
      },
    })
    expect(created.ok(), await created.text()).toBeTruthy()
  }
  await page.evaluate(() => navigator.serviceWorker.ready.then(() => undefined))
  await page.reload()
  await page.waitForFunction(() =>
    localStorage.getItem('scal.offline.agenda')?.includes('Swimming'),
  )

  await context.setOffline(true)
  await page.reload()
  await expect(page.getByRole('heading', { level: 1, name: 'No connection' })).toBeVisible()
  await expect(page.getByTestId('offline-event')).toHaveCount(1)
  await expect(page.getByTestId('offline-event')).toContainText('Swimming')

  await context.setOffline(false)
  await expect(page.getByTestId('calendar-page')).toBeVisible()
  await page.getByTestId('user-menu-trigger').click()
  await page.getByTestId('logout').click()
  await expect(page).toHaveURL(/\/login/)
  expect(await page.evaluate(() => localStorage.getItem('scal.offline.agenda'))).toBeNull()
})
