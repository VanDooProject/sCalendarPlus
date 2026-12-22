import { afterEach, describe, expect, it } from 'vitest'
import type { EventResponse } from '@scalendarplus/api-client'
import { mockBusyEvent, mockCalendars, mockEvent } from '@scalendarplus/api-client/mocks'
import { matchesCategories } from '@/lib/calendarView'
import {
  categoriesChanged,
  eventValues,
  toCreateRequest,
  toMergePatch,
  toOccurrencePatch,
} from '@/lib/eventForm'
import { byTestId, click, mountApp, queryTestId, resetDom, settle, type, until } from './app'
import { useMockApi } from './msw'

useMockApi()
afterEach(resetDom)

const filterButton = (name: string) =>
  [...byTestId('category-filter').querySelectorAll('button')].find(
    (b) => b.textContent?.trim() === name,
  )!

describe('categories', () => {
  it('filters ignoring case; busy items never match a filter', () => {
    const sport: EventResponse = { ...mockEvent, categories: ['Sport'] }
    expect(matchesCategories(sport, [])).toBe(true)
    expect(matchesCategories(sport, ['club', 'sport'])).toBe(true)
    expect(matchesCategories(sport, ['club'])).toBe(false)
    expect(matchesCategories(mockBusyEvent, [])).toBe(true)
    expect(matchesCategories(mockBusyEvent, ['sport'])).toBe(false)
  })

  it('sends changed categories only, never for one occurrence', () => {
    const before = eventValues(mockEvent, 'UTC')
    expect(before.categories).toEqual(['sport'])
    expect(toCreateRequest(before).categories).toEqual(['sport'])
    expect(toCreateRequest({ ...before, categories: [] })).not.toHaveProperty('categories')
    expect(toMergePatch(before, { ...before, title: 'New' })).toEqual({ title: 'New' })
    expect(toMergePatch(before, { ...before, categories: [] })).toEqual({ categories: [] })
    expect(toOccurrencePatch(before, { ...before, categories: ['club'] })).toEqual({})
    expect(categoriesChanged(['a', 'b'], ['b', 'a'])).toBe(false)
  })

  it('stores the chosen filter and clears it', async () => {
    await mountApp('/calendar?view=week')
    await until(() => queryTestId('category-filter') !== null)
    expect(queryTestId('calendar-filtered')).toBeNull()

    filterButton('sport').click()
    await until(() => mockCalendars.filter.categories.length === 1)
    expect(filterButton('sport').getAttribute('aria-pressed')).toBe('true')
    expect(byTestId('calendar-filtered').textContent).toContain('sport')

    // The second change needs the etag of the first.
    filterButton('Club').click()
    await until(() => mockCalendars.filter.categories.length === 2)
    expect(mockCalendars.filter.version).toBe(2)

    await click('calendar-filter-clear')
    expect(mockCalendars.filter.categories).toEqual([])
    expect(queryTestId('calendar-filtered')).toBeNull()
  })

  it('reloads a filter that was changed elsewhere', async () => {
    await mountApp('/calendar?view=week')
    await until(() => queryTestId('category-filter') !== null)
    mockCalendars.filter = { categories: ['Club'], version: 7 }
    filterButton('sport').click()
    await until(() => document.body.textContent!.includes('Your filter was changed elsewhere'))
    expect(mockCalendars.filter).toEqual({ categories: ['Club'], version: 7 })
    expect(filterButton('Club').getAttribute('aria-pressed')).toBe('true')
    expect(filterButton('sport').getAttribute('aria-pressed')).toBe('false')
  })
})

describe('search', () => {
  it('opens with "/", finds events and opens one in the calendar', async () => {
    const { router } = await mountApp('/groups')
    document.body.dispatchEvent(new KeyboardEvent('keydown', { key: '/', bubbles: true }))
    await until(() => queryTestId('event-search-input') !== null)
    expect(byTestId('event-search-status').textContent).toContain('at least two characters')

    await type('event-search-input', 'cafe')
    await until(() => queryTestId('event-search-results') !== null)
    const results = byTestId('event-search-results')
    expect(results.querySelectorAll('li')).toHaveLength(1)
    expect(results.textContent).toContain('Lunch with Max')

    results.querySelector('button')!.click()
    await until(() => queryTestId('event-details') !== null)
    expect(router.currentRoute.value.name).toBe('calendar')
    const lunch = mockCalendars.events.find((e) => e.title === 'Lunch with Max')!
    expect(router.currentRoute.value.query.date).toBe(lunch.start.dateTime!.slice(0, 10))
    expect(byTestId('event-details').textContent).toContain('Lunch with Max')
  })

  it('says when nothing matches', async () => {
    await mountApp('/groups')
    await click('event-search-open')
    await until(() => queryTestId('event-search-input') !== null)
    await type('event-search-input', 'nothing like this')
    await until(() => byTestId('event-search-status').textContent!.includes('No events found'))
    await settle()
    expect(queryTestId('event-search-results')).toBeNull()
  })
})
