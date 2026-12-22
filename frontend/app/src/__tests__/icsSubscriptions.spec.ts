import { http, HttpResponse } from 'msw'
import { afterEach, describe, expect, it } from 'vitest'
import {
  mockCalendar,
  mockCalendars,
  mockReadOnlyCalendar,
  mockSubscription,
  mockSubscriptions,
  resetMockAuth,
} from '@scalenderplus/api-client/mocks'
import { byTestId, click, mountApp, queryTestId, resetDom, type, until } from './app'
import { useMockApi } from './msw'

const server = useMockApi()
afterEach(resetDom)

const text = (testId: string) => queryTestId(testId)?.textContent?.replace(/\s+/g, ' ') ?? ''
const id = mockSubscription.id

async function settings(calendarId = mockCalendar.id) {
  await mountApp(`/calendars/${calendarId}/settings`)
  await until(() => queryTestId('calendar-settings-title') !== null)
}

async function openForm(url: string) {
  await until(() => !byTestId('ics-subscription-add').hasAttribute('disabled'))
  await click('ics-subscription-add')
  await until(() => queryTestId('ics-subscription-url') !== null)
  await type('ics-subscription-url', url)
  await click('ics-subscription-submit')
}

describe('ICS subscriptions', () => {
  it('checks an address, then subscribes', async () => {
    await settings()
    await openForm('webcal://team.example.org/secret/plan.ics')
    await until(() => queryTestId('ics-subscription-preview') !== null)
    expect(text('ics-subscription-preview')).toContain('3 new events')
    expect(text('ics-subscription-private')).toContain('1 event is marked private')

    await type('ics-subscription-name', 'Team plan')
    await click('ics-subscription-submit')
    await until(() => queryTestId('ics-subscription-dialog') === null)
    const created = mockSubscriptions.items.at(-1)!
    expect(created).toMatchObject({ name: 'Team plan', intervalMinutes: 60 })
    await until(() => text(`ics-subscription-status-${created.id}`).includes('Updated'))
    expect(text(`ics-subscription-${created.id}`)).toContain('team.example.org · Every hour')
    expect(text('ics-subscriptions')).not.toContain('secret')
  })

  it('must check again when the address changes, and explains failures', async () => {
    await settings()
    await openForm('https://example.org/a.ics')
    await until(() => queryTestId('ics-subscription-preview') !== null)
    await type('ics-subscription-url', 'https://example.org/missing.ics')
    expect(queryTestId('ics-subscription-preview')).toBeNull()
    await click('ics-subscription-submit')
    await until(() => text('ics-subscription-dialog').includes('there is nothing at this address'))
    await type('ics-subscription-url', 'https://example.org/page')
    await click('ics-subscription-submit')
    await until(() => text('ics-subscription-dialog').includes('There is no calendar at this'))
    expect(mockSubscriptions.items).toHaveLength(1)
  })

  it('offers the upgrade when the plan allows no more subscriptions', async () => {
    server.use(
      http.post('*/api/v1/calendars/:id/ics-subscriptions', () =>
        HttpResponse.json(
          {
            status: 402,
            code: 'plan_limit_reached',
            limit: { key: 'ics_subscriptions', max: 1, used: 1 },
            plan: 'free',
            trialEndsAt: null,
          },
          { status: 402, headers: { 'content-type': 'application/problem+json' } },
        ),
      ),
    )
    await settings()
    await openForm('https://example.org/a.ics')
    await until(() => queryTestId('ics-subscription-preview') !== null)
    await click('ics-subscription-submit')
    await until(() => queryTestId('paywall-dialog') !== null)
    expect(text('paywall-dialog')).toContain('Limit for subscribed calendars reached')
    expect(text('ics-subscription-dialog')).toContain("doesn't allow more subscribed calendars")
  })

  it('shows the last failure, updates now, pauses and resumes', async () => {
    await settings()
    await until(() => text(`ics-subscription-status-${id}`).includes('took too long'))
    await click(`ics-subscription-sync-${id}`)
    await until(() => text(`ics-subscription-status-${id}`).includes('Updated'))
    await click(`ics-subscription-toggle-${id}`)
    await until(() => text(`ics-subscription-status-${id}`).includes('Paused'))
    expect(queryTestId(`ics-subscription-sync-${id}`)).toBeNull()
    await click(`ics-subscription-toggle-${id}`)
    await until(() => text(`ics-subscription-status-${id}`).includes('Updated'))
  })

  it('renames and removes', async () => {
    await settings()
    await until(() => queryTestId(`ics-subscription-edit-${id}`) !== null)
    await click(`ics-subscription-edit-${id}`)
    await until(() => queryTestId('ics-subscription-name') !== null)
    await type('ics-subscription-name', 'League')
    await click('ics-subscription-submit')
    await until(
      () =>
        !text(`ics-subscription-${id}`).includes('League schedule') &&
        !queryTestId('ics-subscription-dialog'),
    )
    await click(`ics-subscription-remove-${id}`)
    await until(() => queryTestId('ics-subscription-remove-submit') !== null)
    await click('ics-subscription-remove-submit')
    await until(() => queryTestId('ics-subscriptions-empty') !== null)
  })

  it('is only offered to managers, and only after confirming the email', async () => {
    await settings(mockReadOnlyCalendar.id)
    expect(queryTestId('ics-subscriptions')).toBeNull()
    resetDom()
    resetMockAuth({ user: { emailVerified: false } })
    await settings()
    expect(queryTestId('ics-subscriptions-verify')).not.toBeNull()
    expect(byTestId('ics-subscription-add').hasAttribute('disabled')).toBe(true)
  })

  it('cannot subscribe frozen calendars', async () => {
    mockCalendars.calendars.find((c) => c.id === mockCalendar.id)!.frozen = true
    await settings()
    await until(() => queryTestId(`ics-subscription-${id}`) !== null)
    expect(byTestId('ics-subscription-add').hasAttribute('disabled')).toBe(true)
    expect(byTestId(`ics-subscription-remove-${id}`).hasAttribute('disabled')).toBe(false)
  })
})
