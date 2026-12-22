import { afterEach, describe, expect, it } from 'vitest'
import { mockGroup, resetMockAuth } from '@scalendarplus/api-client/mocks'
import { defaultConfig, type AppConfig } from '@/config'
import { byTestId, mountApp, queryTestId, resetDom, submit, type, until } from './app'
import { useMockApi } from './msw'

/** Demo/test instances without SMTP (`/config.json` `emailEnabled: false`). */
const config: AppConfig = { ...defaultConfig, environment: 'test', emailEnabled: false }

useMockApi()

afterEach(resetDom)

describe('instance without email', () => {
  it('asks nobody to confirm an email address', async () => {
    resetMockAuth({ user: { emailVerified: false } })
    await mountApp('/calendar', { config })

    expect(queryTestId('verify-banner')).toBeNull()
  })

  it('offers invite links only, also to unverified accounts', async () => {
    resetMockAuth({ user: { emailVerified: false } })
    await mountApp(`/groups/${mockGroup.id}/invites`, { config })
    await until(() => queryTestId('invite-list') !== null)

    expect(queryTestId('invite-email-form')).toBeNull()
    expect(queryTestId('invites-verify-first')).toBeNull()
    expect(byTestId('invite-link-submit').hasAttribute('disabled')).toBe(false)
  })

  it('has no password reset link on the login page', async () => {
    resetMockAuth({ signedIn: false })
    await mountApp('/login', { config })

    expect(byTestId('login-form').textContent).not.toContain('Forgot password')
  })

  it('tells new accounts they can sign in right away', async () => {
    resetMockAuth({ signedIn: false })
    await mountApp('/register', { config })

    await type('register-name', 'Mia')
    await type('register-email', 'new@example.test')
    await type('register-password', 'a long passphrase')
    await type('register-confirm', 'a long passphrase')
    await submit('register-form')

    const done = byTestId('register-done').textContent ?? ''
    expect(done).toContain('Account created')
    expect(done).toContain('new@example.test')
    expect(done).not.toContain('Check your email')
  })
})
