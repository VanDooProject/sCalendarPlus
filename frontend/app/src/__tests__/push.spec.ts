import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { http, mockNotifications, resetMockNotifications } from '@scalendarplus/api-client/mocks'
import { byTestId, click, mountApp, queryTestId, resetDom, settle } from './app'
import { useMockApi } from './msw'

const server = useMockApi()

/** A browser with the Push API: one service worker registration with at most one subscription. */
function fakeBrowser({ subscribedWith = null as string | null, permission = 'granted' } = {}) {
  const make = (key: string) => ({
    options: {
      applicationServerKey: Uint8Array.from(atob(key.replace(/-/g, '+').replace(/_/g, '/')), (c) =>
        c.charCodeAt(0),
      ).buffer,
    },
    toJSON: () => ({
      endpoint: `https://push.example.test/${key}`,
      keys: { p256dh: 'p', auth: 'a' },
    }),
    unsubscribe: vi.fn(async () => {
      browser.subscription = null
      return true
    }),
  })
  const browser = {
    subscription: null as ReturnType<typeof make> | null,
    subscribe: vi.fn(async ({ applicationServerKey }: { applicationServerKey: string }) => {
      browser.subscription = make(applicationServerKey)
      return browser.subscription
    }),
  }
  if (subscribedWith) browser.subscription = make(subscribedWith)
  vi.stubGlobal('PushManager', class {})
  vi.stubGlobal('Notification', { permission, requestPermission: async () => permission })
  Object.defineProperty(navigator, 'serviceWorker', {
    configurable: true,
    value: {
      getRegistration: async () => ({
        pushManager: {
          getSubscription: async () => browser.subscription,
          subscribe: browser.subscribe,
        },
      }),
    },
  })
  return browser
}

const saved: string[] = []

beforeEach(() => {
  saved.length = 0
  resetMockNotifications({ push: { publicKey: 'BKey' } })
  server.use(
    http.put('/api/v1/me/push-subscriptions', async ({ request, response }) => {
      saved.push((await request.json()).endpoint)
      return response(200).json({ id: '01920000-0000-7000-8000-0000000000e1' })
    }),
  )
})

afterEach(() => {
  resetDom()
  vi.unstubAllGlobals()
  Reflect.deleteProperty(navigator, 'serviceWorker')
})

describe('notifications on this device', () => {
  it('are turned on and off', async () => {
    const browser = fakeBrowser()
    await mountApp('/settings/notifications')
    await click('push-enable')
    await settle()
    expect(browser.subscribe).toHaveBeenCalledWith({
      userVisibleOnly: true,
      applicationServerKey: 'BKey',
    })
    expect(saved).toEqual(['https://push.example.test/BKey'])
    expect(byTestId('push-on').textContent).toContain('Notifications are on.')

    await click('push-disable')
    await settle()
    expect(browser.subscription).toBeNull()
    expect(queryTestId('push-enable')).not.toBeNull()
  })

  it('leaves no subscription behind when the server refuses it', async () => {
    const browser = fakeBrowser()
    server.use(http.put('/api/v1/me/push-subscriptions', () => Response.error() as never))
    await mountApp('/settings/notifications')
    await click('push-enable')
    await settle()
    expect(browser.subscribe).toHaveBeenCalled()
    expect(browser.subscription).toBeNull()
    expect(queryTestId('push-on')).toBeNull()
  })

  it('belong to whoever starts the app, and end with the sign-out', async () => {
    const browser = fakeBrowser({ subscribedWith: 'BKey' })
    await mountApp('/groups')
    await settle()
    expect(saved).toEqual(['https://push.example.test/BKey'])

    await click('user-menu-trigger')
    await click('logout')
    await settle()
    expect(browser.subscription).toBeNull()
  })

  it('explain what is missing', async () => {
    fakeBrowser({ permission: 'denied' })
    await mountApp('/settings/notifications')
    await settle()
    expect(byTestId('push-unavailable').textContent).toContain('blocked for this site')
  })

  it('are not offered by browsers or instances that cannot', async () => {
    await mountApp('/settings/notifications')
    expect(byTestId('push-unavailable').textContent).toContain('home screen')
    resetDom()

    resetMockNotifications({ push: { publicKey: null } })
    await mountApp('/settings/notifications')
    expect(queryTestId('push-unavailable')).toBeNull()
    expect(queryTestId('push-event_reminder')).toBeNull()
  })

  it('can be turned off per type, except the summary', async () => {
    await mountApp('/settings/notifications')
    expect(queryTestId('push-digest')).toBeNull()
    byTestId('push-event_reminder').querySelector<HTMLElement>('[role=checkbox]')!.click()
    await settle()
    expect(mockNotifications.types.find((t) => t.type === 'event_reminder')?.push).toBe(false)
  })
})
