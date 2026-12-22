import { afterEach, describe, expect, it } from 'vitest'
import {
  mockCalDavAccount,
  mockCalDavAccounts,
  mockCalDavLink,
  mockCalendars,
} from '@scalendarplus/api-client/mocks'
import {
  byTestId,
  click,
  mountApp,
  queryTestId,
  resetDom,
  submit,
  settle,
  type,
  until,
} from './app'
import { useMockApi } from './msw'

useMockApi()
afterEach(resetDom)

/** Picks an option of a `UiSelect` by its label. */
async function choose(testid: string, label: string) {
  byTestId(testid).dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }))
  await settle()
  const option = [...document.querySelectorAll<HTMLElement>('[role="option"]')].find(
    (o) => o.textContent?.trim() === label,
  )
  if (!option) throw new Error(`No option ${label}`)
  option.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }))
  await settle()
}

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

  it('adds a calendar for booking pages without a calendar here, and warns before removing it', async () => {
    const before = mockCalendars.calendars.length
    await open()
    await click(`caldav-link-${mockCalDavAccount.id}`)
    await until(() => queryTestId('caldav-link-mode') !== null)
    await choose('caldav-link-mode', 'For booking pages only, not copied')
    expect(queryTestId('caldav-link-target')).toBeNull()
    await submit('caldav-link-form')
    const links = () => mockCalDavAccounts.items[0]!.links
    await until(() => links().length === 2)
    expect(links()[1]).toMatchObject({ mode: 'live_only', calendarId: null })
    expect(mockCalendars.calendars).toHaveLength(before)
    resetDom()

    links()[1]!.bookingPageCount = 2
    await open()
    await click(`caldav-unlink-${mockCalDavLink.id}`)
    expect(queryTestId('caldav-confirm-pages')).toBeNull()
    resetDom()
    await open()
    await click(`caldav-disconnect-${mockCalDavAccount.id}`)
    expect(byTestId('caldav-confirm-pages').textContent).toContain('2 booking pages')
    resetDom()
    await open()
    await click(`caldav-unlink-${links()[1]!.id}`)
    expect(byTestId('caldav-confirm-pages').textContent).toContain('2 booking pages')
    await click('caldav-confirm-submit')
    await until(() => links().length === 1)
  })
})
