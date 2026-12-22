import { afterEach, describe, expect, it, vi } from 'vitest'
import { http, mockCalendar, mockEmbedTokens } from '@scalendarplus/api-client/mocks'
import { http as rawHttp, HttpResponse } from 'msw'
import { formatWhen } from '@/lib/eventTimes'
import { parseWidgetView, toWidgetEvent } from '@/lib/embeddedCalendar'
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

const server = useMockApi()

afterEach(() => {
  server.events.removeAllListeners()
  vi.restoreAllMocks()
  resetDom()
})

const page = () => document.body.textContent!.replace(/\s+/g, ' ')
const widget = async (token: string) => {
  const app = await mountApp(`/embed/calendar#${token}`)
  await until(() => document.querySelector('[data-testid="busy-event"]') !== null)
  return app
}
const eventNamed = (title: string) =>
  [...document.querySelectorAll<HTMLElement>('[data-testid="widget-event"]')].find((e) =>
    e.textContent!.includes(title),
  )

describe('embedded calendar', () => {
  it('shows details of public events, busy times without them, and stays an embed page', async () => {
    const urls: string[] = []
    server.events.on('request:start', ({ request }) => void urls.push(request.url))
    const { router } = await widget(mockEmbedTokens.read)
    expect(page()).toContain(mockCalendar.name)
    expect(queryTestId('locale-switcher')).toBeNull()
    expect(byTestId('widget-powered-by').getAttribute('href')).toBe(location.origin)
    const report = new URL(byTestId('widget-report').getAttribute('href')!)
    expect(report.pathname).toBe('/report-abuse')
    expect(decodeURIComponent(report.hash)).toBe(
      `#url=${location.origin}/embed/calendar#${mockEmbedTokens.read}`,
    )

    eventNamed('Training')!.click()
    await until(() => queryTestId('widget-details') !== null)
    expect(page()).toContain('Sports hall')
    expect(page()).toContain('Bring your shoes.')
    expect(document.activeElement?.textContent).toContain('Training')
    await click('widget-back')
    await until(() => queryTestId('widget-calendar') !== null)

    await router.push('/calendar')
    expect(router.currentRoute.value.name).toBe('embed-calendar')
    // The secret travels in a header only.
    expect(urls.length).toBeGreaterThan(0)
    expect(urls.some((u) => u.includes(mockEmbedTokens.read))).toBe(false)
  })

  it('leads to the registration in the same frame and back to the event', async () => {
    const urls: string[] = []
    server.events.on('request:start', ({ request }) => void urls.push(request.url))
    const { router } = await widget(mockEmbedTokens.read)
    await click('widget-next')
    await until(() => eventNamed('Pottery workshop') !== undefined)
    expect(eventNamed('Pottery workshop')!.textContent).toContain('registration open')
    expect(eventNamed('Training')!.textContent).not.toContain('registration open')
    eventNamed('Pottery workshop')!.click()
    await until(() => queryTestId('widget-registration') !== null)
    const title = page()

    await click('widget-register')
    await until(() => queryTestId('booking-form') !== null)
    const { name, query, hash } = router.currentRoute.value
    expect(name).toBe('embed-book')
    expect(query.date).toContain(':2099-')
    expect(hash).toBe(`#${mockEmbedTokens.read}`)

    await click('booking-to-calendar')
    await until(() => queryTestId('widget-details') !== null)
    expect(page()).toBe(title)
    expect(router.currentRoute.value.query.date).toBeUndefined()

    // The dates are known now: the second time the form opens with the date as well.
    await click('widget-register')
    await until(() => queryTestId('booking-form') !== null)
    expect(urls.some((u) => u.includes(mockEmbedTokens.read))).toBe(false)
  })

  it('names a full event without a way to register', async () => {
    const at = (from: string, days: number) =>
      new Date(Date.parse(from) + days * 86_400_000).toISOString()
    const full = { slug: 'x', state: 'full', seatsLeft: 0, requiresApproval: false }
    server.use(
      http.get('/api/v1/embed/calendar/events', ({ query, response }) =>
        response(200).json({
          items: [
            {
              id: '1',
              title: 'Sold out',
              description: null,
              location: null,
              url: null,
              status: 'confirmed',
              color: null,
              start: { utc: at(query.get('from')!, 15) },
              end: { utc: at(query.get('from')!, 16) },
              allDay: false,
              registration: full,
            },
          ],
          truncated: false,
        }),
      ),
    )
    await mountApp(`/embed/calendar#${mockEmbedTokens.read}`)
    await until(() => eventNamed('Sold out') !== undefined)
    eventNamed('Sold out')!.click()
    await until(() => queryTestId('widget-registration') !== null)
    expect(byTestId('widget-registration').textContent).toContain('Fully booked')
    expect(queryTestId('widget-register')).toBeNull()
  })

  it('shows only busy times through a busy link', async () => {
    await widget(mockEmbedTokens.busy)
    expect(document.querySelectorAll('[data-testid="busy-event"]').length).toBeGreaterThan(1)
    expect(queryTestId('widget-event')).toBeNull()
    expect(page()).not.toContain('Training')
  })

  it.each(['', '%', 'unknown'])('explains a link that does not work (%j)', async (token) => {
    await mountApp(`/embed/calendar#${token}`)
    await until(() => page().includes('This calendar is not available'))
    expect(document.querySelector('a[href]')).toBeNull()
  })

  it('stops when the link is revoked while the page is open', async () => {
    await widget(mockEmbedTokens.read)
    server.use(
      rawHttp.get('*/api/v1/embed/calendar/events', () =>
        HttpResponse.json(
          { type: 'about:blank', title: 'Not found', status: 404, code: 'not_found' },
          { status: 404, headers: { 'Content-Type': 'application/problem+json' } },
        ),
      ),
    )
    await click('widget-next')
    await until(() => page().includes('This calendar is not available'))
  })
})

describe('website links', () => {
  const settings = async () => {
    await mountApp(`/calendars/${mockCalendar.id}/settings`)
    await until(() => queryTestId('share-links-list') !== null)
    await click('share-link-create')
    byTestId('share-link-embed').querySelector<HTMLElement>('[role=checkbox]')!.click()
    await settle()
  }

  it('gives the code once and marks the link', async () => {
    await settings()
    await type('share-link-label', 'Club "A" page')
    await submit('share-link-form')
    await until(() => queryTestId('embed-reveal') !== null)
    const code = byTestId('embed-script').textContent!
    const token = /<scal-calendar calendar="([\w-]{43})"/.exec(code)![1]!
    expect(code).toContain('title="Club &quot;A&quot; page"')
    expect(code).toContain('/embed.js"></script>')
    expect(byTestId('embed-link').textContent).toMatch(new RegExp(`/embed/calendar#${token}$`))
    const builder = byTestId('embed-builder') as HTMLSelectElement
    builder.value = 'wix'
    builder.dispatchEvent(new Event('change', { bubbles: true }))
    await settle()
    // Only in the fragment, so that it is never part of a request.
    expect(byTestId('embed-wix-url').textContent).toMatch(
      new RegExp(`/embed\\.js#calendar=${token}$`),
    )
    expect(byTestId('embed-wix-tag').textContent).toBe(
      `scal-calendar-${token.slice(0, 8).toLowerCase()}`,
    )
    expect(byTestId('embed-iframe').textContent).toContain(`/embed/calendar#${token}"`)
    await click('share-link-done')
    await until(() => byTestId('share-links-list').textContent!.includes('on a website'))
    expect(document.body.innerHTML).not.toContain(token)
  })

  it('explains the plan limit', async () => {
    server.use(
      http.post('/api/v1/calendars/{id}/share-links', ({ response }) =>
        response('default').json(
          { type: '', title: '', status: 402, code: 'plan_limit_reached' } as never,
          { status: 402, headers: { 'Content-Type': 'application/problem+json' } },
        ),
      ),
    )
    await settings()
    await submit('share-link-form')
    await until(() => page().includes('no further calendar on a website'))
  })
})

describe('embed.js', () => {
  it('frames the calendar with the secret in the fragment and follows its height', async () => {
    const source = (await import('../../public/embed.js?raw')).default
    document.body.innerHTML = `<div data-scal-calendar="secret" data-lang="de" data-view="agenda"></div><div data-scal-booking="a b"></div>`
    vi.spyOn(document, 'currentScript', 'get').mockReturnValue({
      src: 'https://cal.example/embed.js',
    } as never)
    new Function(source)()
    const [calendar, booking] = [...document.querySelectorAll('iframe')]
    expect(calendar!.src).toBe('https://cal.example/embed/calendar?lang=de&view=agenda#secret')
    expect(booking!.src).toBe('https://cal.example/embed/book/a%20b')

    const height = (origin: string, value: number) =>
      window.dispatchEvent(
        new MessageEvent('message', {
          origin,
          source: calendar!.contentWindow,
          data: { type: 'scal:height', height: value },
        }),
      )
    height('https://evil.example', 5)
    expect(calendar!.style.height).toBe('700px')
    height('https://cal.example', 412.3)
    expect(calendar!.style.height).toBe('413px')
  })
})

describe('widget helpers', () => {
  it('knows its views and formats times in the calendar zone', () => {
    expect(parseWidgetView('agenda')).toBe('agenda')
    expect(parseWidgetView('week')).toBeNull()
    const start = { utc: '2026-11-02T17:00:00Z' }
    expect(
      formatWhen(
        { start, end: { utc: '2026-11-02T19:00:00Z' }, allDay: false },
        'Europe/Berlin',
        'de',
      ),
    ).toMatch(/18:00.*20:00/)
    expect(
      formatWhen(
        { start: { date: '2026-11-02' }, end: { date: '2026-11-03' }, allDay: true },
        'UTC',
        'en',
      ),
    ).not.toContain('–')
  })

  it('uses the event color, else the calendar color', () => {
    const calendar = {
      name: '',
      color: '#112233',
      timeZone: 'UTC',
      level: 'read',
      poweredBy: false,
    }
    const event = {
      id: '1',
      title: null,
      description: null,
      location: null,
      url: null,
      status: null,
      color: null,
      start: { date: '2026-11-02' },
      end: { date: '2026-11-03' },
      allDay: true,
      registration: null,
    }
    expect(toWidgetEvent(event, calendar)).toMatchObject({ color: '#112233', interactive: false })
    expect(toWidgetEvent({ ...event, title: 'A', color: '#445566' }, calendar).color).toBe(
      '#445566',
    )
  })
})
