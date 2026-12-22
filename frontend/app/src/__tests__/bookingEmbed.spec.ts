import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest'
import { mockBookingPage, mockBookings } from '@scalenderplus/api-client/mocks'
import source from '../../public/embed.js?raw'
import { byTestId, mountApp, queryTestId, resetDom, settle } from './app'
import { useMockApi } from './msw'

useMockApi()
afterEach(() => {
  resetDom()
  vi.restoreAllMocks()
})

const origin = 'https://cal.example'

function runScript(query = '') {
  const current = vi
    .spyOn(document, 'currentScript', 'get')
    .mockReturnValue({ src: `${origin}/embed.js${query}` } as never)
  new Function(source)()
  current.mockRestore()
}

function add(tag: string, attributes: Record<string, string> = {}) {
  const element = document.createElement(tag)
  for (const [name, value] of Object.entries(attributes)) element.setAttribute(name, value)
  document.body.append(element)
  return element
}

const frameOf = (element: Element) => (element.shadowRoot ?? element).querySelector('iframe')

const send = (frame: HTMLIFrameElement, data: unknown, from = origin) =>
  window.dispatchEvent(
    new MessageEvent('message', { origin: from, source: frame.contentWindow, data }),
  )

describe('embed.js', () => {
  // Elements stay defined for the whole document, as on a website that loads the script repeatedly.
  beforeAll(() => {
    runScript()
    runScript('?page=first-visit&lang=de')
    runScript('?page=second-visit')
    runScript('?page=second-visit')
    runScript('#calendar=Ab-cD_12345&view=agenda')
  })

  it('starts when the element is added later and follows its attributes', () => {
    const element = add('scal-booking', { page: 'a b', title: 'First', theme: 'dark' })
    const frame = frameOf(element)!
    expect(frame.src).toBe(`${origin}/embed/book/a%20b?theme=dark`)
    expect(frame.title).toBe('First')
    expect(element.style.display).toBe('block')

    element.setAttribute('title', 'Second')
    expect(frameOf(element)).toBe(frame)
    expect(frame.title).toBe('Second')

    element.setAttribute('page', 'other')
    expect(element.shadowRoot!.querySelectorAll('iframe')).toHaveLength(1)
    expect(frameOf(element)!.src).toBe(`${origin}/embed/book/other?theme=dark`)
  })

  it('waits for the page name', () => {
    const element = add('scal-booking')
    expect(frameOf(element)).toBeNull()
    element.setAttribute('page', 'first-visit')
    expect(frameOf(element)).not.toBeNull()
  })

  it('takes the page from the script address, with one tag per page', () => {
    expect(frameOf(add('scal-booking-first-visit'))!.src).toBe(
      `${origin}/embed/book/first-visit?lang=de`,
    )
    expect(frameOf(add('scal-booking-second-visit'))!.src).toBe(`${origin}/embed/book/second-visit`)
  })

  it('shows calendars, with the secret only in fragments', () => {
    const element = add('scal-calendar', { calendar: 'secret', view: 'month', lang: 'de' })
    expect(frameOf(element)!.src).toBe(`${origin}/embed/calendar?lang=de&view=month#secret`)
    expect(frameOf(element)!.title).toBe('Calendar')
    element.setAttribute('view', 'agenda')
    expect(frameOf(element)!.src).toBe(`${origin}/embed/calendar?lang=de&view=agenda#secret`)

    expect(frameOf(add('scal-calendar-ab-cd_12'))!.src).toBe(
      `${origin}/embed/calendar?view=agenda#Ab-cD_12345`,
    )
  })

  it('ignores a page name that is none', () => {
    expect(() => runScript('?page=No%20Page')).not.toThrow()
  })

  it('follows the height and passes on the booking, from its own iframe only', () => {
    const element = add('scal-booking', { page: 'first-visit' })
    const frame = frameOf(element)!
    const booked = vi.fn()
    document.body.addEventListener('scal:booked', booked)
    send(frame, { type: 'scal:height', height: 5 }, 'https://evil.example')
    expect(frame.style.height).toBe('700px')
    send(frame, { type: 'scal:height', height: 412.3 })
    expect(frame.style.height).toBe('413px')
    send(frame, { type: 'scal:booked' })
    expect(booked).toHaveBeenCalledOnce()
    document.body.removeEventListener('scal:booked', booked)
  })

  it('cleans up when removed and starts again when moved', () => {
    const element = add('scal-booking', { page: 'first-visit' })
    const removeListener = vi.spyOn(window, 'removeEventListener')
    element.remove()
    expect(frameOf(element)).toBeNull()
    expect(removeListener).toHaveBeenCalledWith('message', expect.any(Function))
    document.body.append(element)
    expect(element.shadowRoot!.querySelectorAll('iframe')).toHaveLength(1)
  })

  it('still fills elements with data attributes, once', () => {
    const booking = add('div', { 'data-scal-booking': 'a b', 'data-lang': 'de' })
    const calendar = add('div', { 'data-scal-calendar': 'secret', 'data-view': 'agenda' })
    runScript()
    runScript()
    expect([...booking.querySelectorAll('iframe')].map((f) => f.src)).toEqual([
      `${origin}/embed/book/a%20b?lang=de`,
    ])
    expect(frameOf(calendar)!.src).toBe(`${origin}/embed/calendar?view=agenda#secret`)
    expect(frameOf(calendar)!.title).toBe('Calendar')
  })
})

describe('share tab', () => {
  const share = () => mountApp(`/booking/${mockBookingPage.id}/share`)
  async function choose(builder: string) {
    const control = byTestId('booking-share-builder') as HTMLSelectElement
    control.value = builder
    control.dispatchEvent(new Event('change', { bubbles: true }))
    await settle(1)
  }
  const steps = () => byTestId('booking-share-steps').querySelectorAll('li').length

  it('gives the code or the values each website builder asks for', async () => {
    await share()
    const page = mockBookings.pages[0]!.page
    expect(byTestId('booking-share-link').textContent).toBe(page.url)
    expect(byTestId('booking-share-script').textContent).toContain(
      '<scal-booking page="first-call"',
    )
    expect(document.body.textContent).toContain('Core, Plus and Advanced')
    expect(steps()).toBe(3)
    expect(queryTestId('booking-share-iframe')).toBeNull()

    await choose('wix')
    expect(byTestId('booking-share-wix-url').textContent).toBe(`${page.scriptUrl}?page=first-call`)
    expect(byTestId('booking-share-wix-tag').textContent).toBe('scal-booking-first-call')
    expect(queryTestId('booking-share-script')).toBeNull()
    expect(byTestId('booking-share-iframe').textContent).toContain(page.embedUrl)

    await choose('other')
    expect(byTestId('booking-share-script').textContent).toContain('/embed.js"></script>')
    expect(steps()).toBe(1)
  })
})
