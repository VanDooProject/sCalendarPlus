import { afterEach, describe, expect, it } from 'vitest'
import { mockApiTokens, resetMockAuth } from '@scalenderplus/api-client/mocks'
import { byTestId, click, mountApp, queryTestId, resetDom, submit, type, until } from './app'
import { useMockApi } from './msw'

useMockApi()
afterEach(resetDom)

const open = async () => {
  await mountApp('/settings/api-tokens')
  await until(() => queryTestId('api-tokens') !== null)
}

describe('API tokens', () => {
  it('creates a token and shows the secret once', async () => {
    await open()
    expect(byTestId('api-tokens').textContent).toContain('Backup script')
    expect(byTestId('api-tokens').textContent).toContain(
      'Events: Read, Calendars and sharing: Read',
    )

    await click('api-token-new')
    await submit('api-token-form')
    expect(byTestId('field-error').textContent).toContain('Please fill in this field.')
    await type('api-token-name', 'CLI ')
    await submit('api-token-form')

    await until(() => queryTestId('api-token-secret') !== null)
    const secret = byTestId('api-token-secret').textContent!
    expect(secret).toMatch(/^scal_pat_/)
    expect(mockApiTokens.items.at(-1)).toMatchObject({
      name: 'CLI',
      scopes: ['events:read', 'calendars:read'],
    })
    expect(mockApiTokens.items.at(-1)!.expiresAt).not.toBeNull()

    await click('api-token-done')
    expect(queryTestId('api-token-secret')).toBeNull()
    expect(document.body.textContent).not.toContain(secret)
    expect(byTestId('api-tokens').querySelectorAll('li')).toHaveLength(2)
  })

  it('shows the plan limit in the dialog', async () => {
    mockApiTokens.freePlan = true
    await open()
    await click('api-token-new')
    await type('api-token-name', 'Second')
    await submit('api-token-form')
    expect(byTestId('form-error').textContent).toContain("You've reached the limit of your plan.")
  })

  it('revokes after confirming', async () => {
    await open()
    byTestId('api-tokens').querySelector('button')!.click()
    await until(() => queryTestId('api-token-revoke-confirm') !== null)
    await click('api-token-revoke-confirm')
    await until(() => queryTestId('api-tokens-empty') !== null)
    expect(mockApiTokens.items).toEqual([])
  })

  it('needs a verified email address', async () => {
    resetMockAuth({ user: { emailVerified: false } })
    await open()
    expect((byTestId('api-token-new') as HTMLButtonElement).disabled).toBe(true)
  })
})
