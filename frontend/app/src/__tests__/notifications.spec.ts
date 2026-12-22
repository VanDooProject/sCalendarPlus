import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  http,
  mockNotifications,
  mockProblem,
  resetMockNotifications,
} from '@scalendarplus/api-client/mocks'
import { byTestId, click, mountApp, queryTestId, resetDom, settle } from './app'
import { useMockApi } from './msw'

const server = useMockApi()

afterEach(() => {
  vi.useRealTimers()
  resetDom()
})

const linked = {
  available: true,
  linked: true,
  chatName: 'FC Lions board',
  linkedAt: '2026-10-05T08:00:00Z',
}

describe('notification settings', () => {
  it('shows the links and notices when the chat gets linked', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'], shouldAdvanceTime: false })
    await mountApp('/settings/notifications')
    await click('telegram-link')

    expect(byTestId('telegram-open').getAttribute('href')).toBe(
      'https://t.me/scal_mock_bot?start=mock-code',
    )
    expect(byTestId('telegram-open-group').getAttribute('href')).toContain('startgroup=')
    expect(byTestId('telegram-command').textContent).toContain('/start mock-code')

    for (let i = 0; i < 2; i++) {
      vi.advanceTimersByTime(3000)
      await settle()
    }
    expect(byTestId('telegram-linked').textContent).toContain('@mia_tg')
    expect(byTestId('toast').textContent).toContain('Telegram is linked.')
  })

  it('sends a test message and unlinks', async () => {
    resetMockNotifications({ telegram: linked })
    await mountApp('/settings/notifications')
    expect(byTestId('telegram-linked').textContent).toContain('FC Lions board')

    await click('telegram-test')
    expect(byTestId('toast').textContent).toContain('Test message is on its way.')

    await click('telegram-unlink')
    expect(mockNotifications.telegram.linked).toBe(false)
    expect(queryTestId('telegram-link')).not.toBeNull()
  })

  it('says so when the instance has no bot', async () => {
    resetMockNotifications({ telegram: { ...linked, available: false, linked: false } })
    await mountApp('/settings/notifications', { locale: 'de' })
    expect(byTestId('telegram-unavailable').textContent).toContain('nicht eingerichtet')
    expect(queryTestId('telegram-link')).toBeNull()
  })

  it('shows why no link could be created', async () => {
    server.use(
      http.post('/api/v1/me/telegram/link', ({ response }) =>
        response('default').json(
          mockProblem('service_unavailable', 503, '/api/v1/me/telegram/link'),
          { status: 503 },
        ),
      ),
    )
    await mountApp('/settings/notifications')
    await click('telegram-link')
    expect(queryTestId('form-error')).not.toBeNull()
    expect(queryTestId('telegram-link')).not.toBeNull()
  })

  it('labels every type, also one this version does not know', async () => {
    resetMockNotifications({
      telegram: linked,
      types: [
        { type: 'group_invite', telegram: 'silent', email: null, push: true },
        { type: 'brand_new', telegram: 'on', email: true, push: true },
      ],
    })
    await mountApp('/settings/notifications')
    expect(byTestId('telegram-mode-group_invite').getAttribute('aria-label')).toBe(
      'Telegram: Group invitations',
    )
    expect(byTestId('telegram-mode-group_invite').textContent).toContain('Without sound')
    expect(byTestId('telegram-mode-brand_new').getAttribute('aria-label')).toBe(
      'Telegram: brand_new',
    )
  })
})
