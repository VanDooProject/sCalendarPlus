import { afterEach, describe, expect, it } from 'vitest'
import { mockWebhooks, resetMockAuth } from '@scalendarplus/api-client/mocks'
import {
  byTestId,
  click,
  mountApp,
  queryTestId,
  resetDom,
  settle,
  submit,
  type,
  until,
} from './app'
import { useMockApi } from './msw'

useMockApi()
afterEach(resetDom)

const lions = '0192f2c4-0000-7000-8000-000000000301'

const open = async () => {
  await mountApp('/settings/webhooks')
  await until(() => queryTestId('webhooks') !== null)
}
const tick = async (testid: string) => {
  byTestId(testid).querySelector<HTMLElement>('[role=checkbox]')!.click()
  await settle()
}

describe('webhooks', () => {
  it('adds a webhook and shows its secret once', async () => {
    await open()
    await click('webhook-new')
    await submit('webhook-form')
    expect(byTestId('field-error').textContent).toContain('Enter an https:// address')
    expect(byTestId('webhook-calendars-error').textContent).toContain('at least one calendar')

    await type('webhook-url', 'https://hooks.example.org/in')
    await tick(`webhook-calendar-${lions}`)
    await tick('webhook-type-event.deleted')
    await submit('webhook-form')
    await until(() => queryTestId('webhook-secret') !== null)
    const secret = byTestId('webhook-secret').textContent!
    expect(secret).toMatch(/^whsec_/)
    expect(mockWebhooks.items.at(-1)).toMatchObject({
      name: 'hooks.example.org',
      calendarIds: [lions],
      events: ['event.created', 'event.updated'],
    })

    await click('webhook-secret-done')
    expect(document.body.textContent).not.toContain(secret)
    expect(byTestId('webhooks').children).toHaveLength(2)
  })

  it('edits, pauses and removes', async () => {
    await open()
    expect(byTestId('webhooks').textContent).toContain('FC Lions – Club')
    expect(byTestId('webhooks').textContent).toContain('The last message failed.')
    await click('webhook-edit')
    await type('webhook-name', 'Website')
    await submit('webhook-form')
    await until(() => byTestId('webhooks').textContent!.includes('Website'))
    await click('webhook-toggle')
    await until(() => byTestId('webhooks').textContent!.includes('Paused'))
    expect(mockWebhooks.items[0]).toMatchObject({ name: 'Website', enabled: false })
    await click('webhook-remove')
    await click('webhook-remove-confirm')
    await until(() => queryTestId('webhooks-empty') !== null)
  })

  it('shows deliveries and sends a test message', async () => {
    await open()
    await click('webhook-log')
    await until(() => queryTestId('webhook-entries') !== null)
    const entries = byTestId('webhook-entries')
    expect(entries.children[0]!.textContent).toContain(
      'Waiting · the server answered with an error (HTTP 503)',
    )
    await click('webhook-test')
    await until(() => byTestId('webhook-entries').children.length === 3)
    expect(byTestId('webhook-entries').children[0]!.textContent).toContain('Test message')
  })

  it('needs a verified email address and a plan with webhooks', async () => {
    resetMockAuth({ user: { emailVerified: false } })
    await open()
    expect((byTestId('webhook-new') as HTMLButtonElement).disabled).toBe(true)
    resetDom()
    resetMockAuth()
    Object.assign(mockWebhooks, { items: [], max: 0 })
    await mountApp('/settings/webhooks')
    await until(() => document.body.textContent!.includes('does not include webhooks'))
    expect((byTestId('webhook-new') as HTMLButtonElement).disabled).toBe(true)
  })
})
