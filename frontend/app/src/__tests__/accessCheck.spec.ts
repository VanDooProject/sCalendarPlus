import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { edition } from '@edition'
import { mockAuth, resetMockAuth } from '@scalendarplus/api-client/mocks'
import { byTestId, click, mountApp, queryTestId, resetDom, until } from './app'
import { useMockApi } from './msw'

useMockApi()

beforeEach(() => {
  resetMockAuth({ signedIn: true })
  edition.features.accessCheck = true
})
afterEach(() => {
  resetDom()
  delete edition.features.accessCheck
})

describe('access check', () => {
  it('is only there in editions that offer it', async () => {
    delete edition.features.accessCheck
    await mountApp('/settings')
    await until(() => queryTestId('profile-form') !== null)
    expect(queryTestId('access-check')).toBeNull()
  })

  it('signs out the other devices', async () => {
    await mountApp('/settings')
    await until(() => queryTestId('access-check-sign-out') !== null)
    expect(byTestId('access-check-devices').textContent).toContain('One other device')

    await click('access-check-sign-out')
    await until(() => queryTestId('access-check-sign-out') === null)
    expect(mockAuth.sessions.every((s) => s.current)).toBe(true)
    expect(byTestId('access-check-devices').textContent).toContain('No other device')
  })

  it('leads to replacing all feed addresses', async () => {
    const { router } = await mountApp('/settings')
    await until(() => queryTestId('access-check-replace') !== null)
    await click('access-check-replace')
    await until(() => router.currentRoute.value.name === 'settings-feeds')
    await until(() => document.body.textContent!.includes('Replace all feed addresses?'))
  })
})
