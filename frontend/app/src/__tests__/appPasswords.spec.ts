import { afterEach, describe, expect, it } from 'vitest'
import { edition } from '@edition'
import { mockAppPassword, mockAppPasswords, mockUser } from '@scalendarplus/api-client/mocks'
import { byTestId, click, mountApp, queryTestId, resetDom, submit, type, until } from './app'
import { useMockApi } from './msw'

useMockApi()
afterEach(resetDom)

const value = (testid: string) => (byTestId(testid) as HTMLInputElement).value

describe('app passwords', () => {
  it.each(['/settings/feeds', '/help/calendar-apps'])(
    'names the app on %s',
    async (path) => {
      await mountApp(path)
      await until(() => document.body.textContent.includes('CalDAV'))
      expect(document.body.textContent).toContain(edition.brand.name)
      expect(document.body.textContent).not.toContain('app.name')
    },
    15_000,
  )

  it('creates one and shows what the calendar app asks for, once', async () => {
    await mountApp('/settings/feeds')
    await until(() => queryTestId('app-passwords-list') !== null)
    expect(byTestId(`app-password-${mockAppPassword.id}`).textContent).toContain('iPhone')

    await click('app-password-create')
    await submit('app-password-form')
    expect(mockAppPasswords.items).toHaveLength(1) // the name is required

    await type('app-password-name', ' Laptop ')
    await submit('app-password-form')
    await until(() => queryTestId('caldav-password') !== null)
    expect(value('caldav-server')).toBe('http://localhost:5173/dav/')
    expect(value('caldav-user')).toBe(mockUser.email)
    const secret = value('caldav-password')
    expect(secret).toMatch(/^mock-/)
    expect(mockAppPasswords.items.map((p) => p.name)).toEqual(['iPhone', 'Laptop'])

    await click('app-password-done')
    expect(document.body.innerHTML).not.toContain(secret)
    // The first test of the file also loads the lazy route chunks.
  }, 15_000)

  it('revokes one after a confirmation', async () => {
    await mountApp('/settings/feeds')
    await until(() => queryTestId('app-passwords-list') !== null)
    await click(`app-password-revoke-${mockAppPassword.id}`)
    expect(mockAppPasswords.items).toHaveLength(1)
    await click('app-password-revoke-submit')
    await until(() => queryTestId('app-passwords-empty') !== null)
    expect(mockAppPasswords.items).toHaveLength(0)
  })
})
