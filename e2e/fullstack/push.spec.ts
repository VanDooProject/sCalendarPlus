import { createECDH, randomBytes } from 'node:crypto'
import { expect, test } from '@playwright/test'
import { linkTo, waitForEmail } from './mailpit'

const password = 'e2e correct horse battery'
const unsafe = { 'X-Requested-With': 'scal' }

// Playwright's default headless shell denies notifications whatever the context grants.
test.use({ channel: 'chromium' })

/**
 * Web push in the real service worker. Chromium's push service (Google's) is replaced on both sides:
 * the page gets a made-up subscription, and the message a browser would decrypt is handed to the
 * service worker through DevTools. What the worker sends is covered by the backend's WebPushTests.
 * The stack needs WEB_PUSH_PUBLIC_KEY and WEB_PUSH_PRIVATE_KEY.
 */
test('turns on notifications of the device and shows a pushed reminder', async ({ browser }) => {
  const context = await browser.newContext({ permissions: ['notifications'] })
  const page = await context.newPage()
  const email = `e2e-push-${Date.now()}-${Math.random().toString(36).slice(2, 8)}@example.test`
  const registered = await page.request.post('/api/v1/auth/register', {
    headers: unsafe,
    data: { email, password, displayName: 'Push', locale: 'en', timeZone: 'Europe/Berlin' },
  })
  expect(registered.ok()).toBeTruthy()
  await page.goto(linkTo(await waitForEmail(page.request, email, /confirm your email/i), '/verify-email'))
  await expect(page.getByRole('heading', { name: 'Email address confirmed' })).toBeVisible()
  const login = await page.request.post('/api/v1/auth/login', {
    headers: unsafe,
    data: { email, password },
  })
  expect(login.ok()).toBeTruthy()

  await context.addInitScript(
    (json) => {
      let subscription: PushSubscription | null = null
      PushManager.prototype.getSubscription = async () => subscription
      PushManager.prototype.subscribe = async () =>
        (subscription = {
          toJSON: () => json,
          unsubscribe: async () => {
            subscription = null
            return true
          },
        } as unknown as PushSubscription)
    },
    {
      endpoint: `https://push.example.test/${randomBytes(8).toString('hex')}`,
      keys: {
        p256dh: createECDH('prime256v1').generateKeys('base64url'),
        auth: randomBytes(16).toString('base64url'),
      },
    },
  )

  const devTools = await context.newCDPSession(page)
  let registrationId = ''
  devTools.on('ServiceWorker.workerVersionUpdated', ({ versions }) => {
    registrationId = versions.find((v) => v.status === 'activated')?.registrationId ?? registrationId
  })
  await devTools.send('ServiceWorker.enable')
  await page.goto('/settings/notifications')
  await expect.poll(() => registrationId).not.toBe('')
  await page.reload() // the service worker was installed by the first visit

  await page.getByTestId('push-enable').click()
  await expect(page.getByTestId('push-on')).toBeVisible()

  await devTools.send('ServiceWorker.deliverPushMessage', {
    origin: new URL(page.url()).origin,
    registrationId,
    data: JSON.stringify({ title: 'Reminder: Training', body: 'Pitch 2', url: '/calendar?view=day' }),
  })
  await expect
    .poll(() =>
      page.evaluate(async () =>
        (await (await navigator.serviceWorker.ready).getNotifications()).map((n) => [
          n.title,
          n.body,
          (n.data as { url: string }).url,
        ]),
      ),
    )
    .toEqual([['Reminder: Training', 'Pitch 2', '/calendar?view=day']])

  await page.getByTestId('push-disable').click()
  await expect(page.getByTestId('push-enable')).toBeVisible()
  await context.close()
})
