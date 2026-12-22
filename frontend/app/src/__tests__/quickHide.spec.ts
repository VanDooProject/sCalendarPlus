import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { edition } from '@edition'
import { http, mockAuth, mockUser, resetMockAuth } from '@scalenderplus/api-client/mocks'
import { sessionQueryKey } from '@/composables/session'
import { byTestId, click, mountApp, queryTestId, resetDom, settle, unmountApp, until } from './app'
import { useMockApi } from './msw'

const server = useMockApi()

beforeEach(() => {
  resetMockAuth({ signedIn: true })
  edition.features.quickHide = true
})
afterEach(() => {
  resetDom()
  delete edition.features.quickHide
})

function press(key: string, times: number) {
  for (let i = 0; i < times; i++) {
    document.body.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true }))
  }
}

describe('quick-hide', () => {
  it('is only there in editions that offer it', async () => {
    delete edition.features.quickHide
    localStorage.setItem('scal.hidden', '1')
    await mountApp('/calendar')
    expect(queryTestId('quick-hide')).toBeNull()
    expect(queryTestId('quick-hide-screen')).toBeNull()
    press('Shift', 3)
    await settle()
    expect(queryTestId('quick-hide-screen')).toBeNull()
  })

  it('switches to a neutral screen, forgets the account and signs out', async () => {
    const { queryClient, router } = await mountApp('/calendar')
    await click('quick-hide')

    expect(document.body.textContent).not.toContain('sCalenderPlus')
    expect(document.body.textContent).not.toContain(mockUser.displayName)
    expect(document.title).toBe('Clock')
    expect(queryClient.getQueryData(sessionQueryKey)).toBeNull()
    expect(mockAuth.signedIn).toBe(false)

    await click('quick-hide-continue')
    await until(() => queryTestId('login-form') !== null)
    expect(router.currentRoute.value.fullPath).toBe('/login')
    expect(byTestId('login-form')).toBeTruthy()
    expect(localStorage.getItem('scal.hidden')).toBeNull()
  })

  it('reacts to three quick presses of Shift, not to Shift while typing', async () => {
    await mountApp('/calendar')
    press('Shift', 2)
    press('A', 1)
    press('Shift', 2)
    await settle()
    expect(queryTestId('quick-hide-screen')).toBeNull()

    press('Shift', 1)
    await settle()
    expect(byTestId('quick-hide-screen')).toBeTruthy()
  })

  it('stays hidden after a reload and until the sign-out went through', async () => {
    server.use(
      http.post('/api/v1/auth/logout', ({ response }) => response.untyped(Response.error())),
    )
    await mountApp('/calendar')
    await click('quick-hide')
    unmountApp()
    await mountApp('/calendar')
    expect(byTestId('quick-hide-screen')).toBeTruthy()

    await click('quick-hide-continue')
    expect(byTestId('quick-hide-screen').textContent).toContain('No connection.')
    expect(mockAuth.signedIn).toBe(true)

    server.resetHandlers()
    await click('quick-hide-continue')
    await until(() => queryTestId('login-form') !== null)
    expect(byTestId('login-form')).toBeTruthy()
    expect(mockAuth.signedIn).toBe(false)
  })

  it('hides the other tabs too', async () => {
    await mountApp('/calendar')
    window.dispatchEvent(new StorageEvent('storage', { key: 'scal.hidden', newValue: '1' }))
    await settle()
    expect(byTestId('quick-hide-screen')).toBeTruthy()
  })
})
