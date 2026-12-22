import { Temporal } from 'temporal-polyfill'
import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  http,
  mockCalendars,
  mockCredentials,
  resetMockAuth,
} from '@scalenderplus/api-client/mocks'
import {
  offlineAgendaDays,
  readOfflineAgenda,
  saveOfflineAgenda,
  startOfflineAgenda,
  type OfflineAgenda,
  type OfflineEvent,
} from '@/lib/offlineAgenda'
import { byTestId, click, mountApp, queryTestId, resetDom, submit, type, until } from './app'
import { useMockApi } from './msw'

const server = useMockApi()
afterEach(() => {
  vi.restoreAllMocks()
  resetDom()
})

const event = (id: string, start: string, end: string, allDay = false): OfflineEvent => ({
  id,
  title: id,
  busy: false,
  start,
  end,
  allDay,
  color: '#123456',
  location: null,
})
const agenda = (events: OfflineEvent[]): OfflineAgenda => ({
  version: 1,
  savedAt: '2026-11-02T08:00:00Z',
  timeZone: 'Europe/Berlin',
  from: '2026-11-02',
  to: '2026-11-16',
  events,
})
const at = (value: string) => Temporal.Instant.from(value)
const stored = () => localStorage.getItem('scal.offline.agenda')

describe('stored agenda', () => {
  it('lists events on every day they touch, from today on', () => {
    const days = offlineAgendaDays(
      agenda([
        event('night', '2026-11-03T21:00:00Z', '2026-11-04T05:00:00Z'),
        event('camp', '2026-11-04', '2026-11-06', true),
        // Ends at midnight in Berlin: not on the 5th.
        event('evening', '2026-11-04T18:00:00Z', '2026-11-04T23:00:00Z'),
      ]),
      at('2026-11-03T12:00:00Z'),
    )
    expect(days).toHaveLength(13)
    const ids = Object.fromEntries(days.map((d) => [d.date, d.events.map((e) => e.id)]))
    expect(ids['2026-11-02']).toBeUndefined()
    expect(ids['2026-11-03']).toEqual(['night'])
    expect(ids['2026-11-04']).toEqual(['camp', 'night', 'evening'])
    expect(ids['2026-11-05']).toEqual(['camp'])
    expect(ids['2026-11-06']).toEqual([])
  })

  it('stores nothing without permission, and is deleted once its days are over', () => {
    saveOfflineAgenda(agenda([]))
    expect(stored()).toBeNull()

    startOfflineAgenda(true)
    saveOfflineAgenda(agenda([]))
    expect(readOfflineAgenda(at('2026-11-15T12:00:00Z'))).not.toBeNull()
    // Midnight of the 16th in Berlin.
    expect(readOfflineAgenda(at('2026-11-15T23:00:00Z'))).toBeNull()
    expect(stored()).toBeNull()
  })

  it('does not survive the login of somebody else', () => {
    startOfflineAgenda(true)
    saveOfflineAgenda(agenda([]))
    startOfflineAgenda(false)
    expect(stored()).toBeNull()
  })
})

describe('offline', () => {
  async function login(remember: boolean) {
    resetMockAuth({ signedIn: false })
    const app = await mountApp('/login')
    await type('login-email', 'mia@example.test')
    await type('login-password', mockCredentials.password)
    if (remember) byTestId('login-remember').querySelector('button')!.click()
    await submit('login-form')
    await until(() => queryTestId('calendar-page') !== null)
    return app
  }
  const failNetwork = () =>
    server.use(
      http.get('/api/v1/me', () => Response.error()),
      http.get('/api/v1/events', () => Response.error()),
    )

  it('keeps the shown calendars after "Keep me signed in" and shows them without a connection', async () => {
    const hidden = mockCalendars.calendars.find((c) => c.name === 'Mia')!
    mockCalendars.prefs[hidden.id] = { hidden: true, color: null, version: 1 }
    await login(true)
    await until(() => stored() !== null)
    expect(stored()).toContain('Team practice')
    expect(stored()).not.toContain('Lunch with Max')
    const kept = { ...localStorage }
    // Offline there is no profile: the agenda knows the chosen clock.
    const agendaKey = 'scal.offline.agenda'
    expect(JSON.parse(kept[agendaKey])).toMatchObject({ timeFormat: 'auto' })
    kept[agendaKey] = JSON.stringify({ ...JSON.parse(kept[agendaKey]), timeFormat: '24h' })

    // The app is opened again, offline.
    resetDom()
    Object.entries(kept).forEach(([key, value]) => localStorage.setItem(key, value as string))
    failNetwork()
    vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
    await mountApp('/calendar')
    await until(() => queryTestId('offline-agenda') !== null)
    expect(byTestId('offline-agenda').textContent).toContain('Team practice')
    expect(byTestId('offline-agenda').textContent).not.toMatch(/\d\s[AP]M/)
    expect(queryTestId('api-unavailable')).toBeNull()

    // The connection returns.
    server.resetHandlers()
    window.dispatchEvent(new Event('online'))
    await until(() => queryTestId('calendar-page') !== null)
    expect(queryTestId('offline-agenda')).toBeNull()
  })

  it('stores nothing after a login without "Keep me signed in"', async () => {
    await login(false)
    await until(() => document.querySelector('[data-testid=calendar-event]') !== null)
    expect(stored()).toBeNull()
  })

  it('is deleted by a sign-out that fails, and nothing is stored afterwards', async () => {
    const { queryClient } = await login(true)
    await until(() => stored() !== null)
    server.use(http.post('/api/v1/auth/logout', () => Response.error()))
    byTestId('user-menu-trigger').dispatchEvent(
      new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }),
    )
    await until(() => queryTestId('logout') !== null)
    await click('logout')
    expect(stored()).toBeNull()
    await queryClient.refetchQueries({ queryKey: ['events'] })
    expect(stored()).toBeNull()
  })

  it('is deleted when the session has ended on the server', async () => {
    const { queryClient } = await login(true)
    await until(() => stored() !== null)
    resetMockAuth({ signedIn: false })
    await queryClient.refetchQueries({ queryKey: ['events'] })
    expect(stored()).toBeNull()
  })
})
