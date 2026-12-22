import { afterEach, describe, expect, it } from 'vitest'
import {
  mockCalDavAccount,
  mockCalDavAccounts,
  mockCalDavLink,
  mockCalendars,
} from '@scalenderplus/api-client/mocks'
import { byTestId, click, mountApp, queryTestId, resetDom, submit, type, until } from './app'
import { useMockApi } from './msw'

useMockApi()
afterEach(resetDom)

const card = `caldav-account-${mockCalDavAccount.id}`
async function open() {
  await mountApp('/settings/feeds')
  await until(() => queryTestId('caldav-accounts-empty') !== null || queryTestId(card) !== null)
}

describe('connected calendar accounts', () => {
  it('connects an account and syncs one of its calendars with a new one', async () => {
    mockCalDavAccounts.items = []
    const before = mockCalendars.calendars.length
    await open()
    await click('caldav-connect')
    await submit('caldav-connect-form')
    expect(mockCalDavAccounts.items).toHaveLength(0) // everything is required

    await type('caldav-username', 'mia@example.com')
    await type('caldav-account-password', 'wrong')
    await submit('caldav-connect-form')
    await until(() => byTestId('caldav-connect-form').textContent!.includes('app-specific'))
    expect(mockCalDavAccounts.items).toHaveLength(0)

    await type('caldav-account-password', 'right')
    await submit('caldav-connect-form')
    await until(() => queryTestId('caldav-link-remote') !== null)
    expect(mockCalDavAccounts.items[0]).toMatchObject({
      name: 'Zoho Calendar',
      serverUrl: 'https://calendar.zoho.com/',
    })

    await submit('caldav-link-form')
    await until(() => mockCalDavAccounts.items[0]!.links.length === 1)
    expect(mockCalDavAccounts.items[0]!.links[0]).toMatchObject({ mode: 'two_way', name: 'Work' })
    expect(mockCalendars.calendars).toHaveLength(before + 1)
    // The first test of the file also loads the lazy route chunks.
  }, 15_000)

  it('asks for a new password when the server refuses the old one', async () => {
    mockCalDavAccounts.items[0]!.needsReconnect = true
    await open()
    expect(queryTestId(`caldav-sync-${mockCalDavLink.id}`)).toBeNull()
    await click(`caldav-reconnect-${mockCalDavAccount.id}`)
    await type('caldav-account-password', 'right')
    await submit('caldav-connect-form')
    await until(() => queryTestId(`caldav-sync-${mockCalDavLink.id}`) !== null)
    expect(mockCalDavAccounts.items[0]!.needsReconnect).toBe(false)
  })

  it('deletes many events only after a confirmation', async () => {
    Object.assign(mockCalDavAccounts.items[0]!.links[0]!, {
      pendingDeletions: 12,
      lastError: 'many_deletions',
    })
    await open()
    await click(`caldav-deletions-${mockCalDavLink.id}`)
    expect(byTestId('caldav-confirm-dialog').textContent).toContain('12')
    expect(mockCalDavAccounts.items[0]!.links[0]!.pendingDeletions).toBe(12)
    await click('caldav-confirm-submit')
    await until(() => queryTestId(`caldav-deletions-${mockCalDavLink.id}`) === null)
  })

  it('stops syncing a calendar and disconnects the account', async () => {
    await open()
    await click(`caldav-unlink-${mockCalDavLink.id}`)
    await click('caldav-confirm-submit')
    await until(() => queryTestId(`caldav-linked-${mockCalDavLink.id}`) === null)
    await click(`caldav-disconnect-${mockCalDavAccount.id}`)
    await click('caldav-confirm-submit')
    await until(() => queryTestId('caldav-accounts-empty') !== null)
  })
})
