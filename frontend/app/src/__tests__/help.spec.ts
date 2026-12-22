import { afterEach, describe, expect, it } from 'vitest'
import { byTestId, mountApp, queryTestId, resetDom, until } from './app'
import { useMockApi } from './msw'

useMockApi()

afterEach(resetDom)

const text = (element: Element | null) => element?.textContent?.replace(/\s+/g, ' ').trim() ?? ''

describe('calendar apps guide', () => {
  it('covers Apple, Google, Outlook and Thunderbird with their refresh behaviour', async () => {
    await mountApp('/help/calendar-apps')
    await until(() => queryTestId('help-calendar-apps') !== null)

    for (const app of ['apple', 'google', 'outlook', 'thunderbird']) {
      expect(text(byTestId(`help-${app}`))).toContain('Refresh:')
    }
    expect(text(byTestId('help-google'))).toContain('From URL')
    expect(byTestId('help-link').getAttribute('href')).toBe('/help/calendar-apps')
  })
})
