import { afterEach, describe, expect, it } from 'vitest'
import { mockAuth, resetMockAuth } from '@scalenderplus/api-client/mocks'
import { clockOptions, formatWallTime, parseWallTime } from '@/lib/timeFormat'
import { byTestId, click, mountApp, resetDom, settle, submit, until } from './app'
import { useMockApi } from './msw'

useMockApi()
afterEach(resetDom)

const spaces = (text: string) => text.replace(/\s/g, ' ')

describe('wall times', () => {
  it.each([
    ['en', 'auto', '2:30 PM'],
    ['de', 'auto', '14:30'],
    ['en', '24h', '14:30'],
    ['de', '12h', '2:30 PM'],
  ])('shows them in %s with %s as %s', (locale, format, text) => {
    expect(spaces(formatWallTime('14:30', locale, clockOptions(format)))).toBe(text)
  })

  it('shows midnight and the morning with two digits on the 24-hour clock', () => {
    expect(formatWallTime('00:05', 'en', clockOptions('24h'))).toBe('00:05')
    expect(formatWallTime('09:00', 'de', clockOptions('24h'))).toBe('09:00')
  })

  it.each([
    ['14:30', '14:30'],
    ['1430', '14:30'],
    ['930', '09:30'],
    ['9.30', '09:30'],
    [' 9 ', '09:00'],
    ['2:30 PM', '14:30'],
    ['2:30\u202fp.m.', '14:30'],
    ['12 am', '00:00'],
    ['12pm', '12:00'],
    ['24:00', null],
    ['14:60', null],
    ['14 pm', null],
    ['noon', null],
    ['', null],
  ])('reads %j as %j', (text, time) => {
    expect(parseWallTime(text)).toBe(time)
  })
})

describe('time format setting', () => {
  const input = (id: string) => byTestId(id) as HTMLInputElement

  async function enter(id: string, text: string) {
    input(id).value = text
    input(id).dispatchEvent(new Event('input', { bubbles: true }))
    input(id).dispatchEvent(new Event('change', { bubbles: true }))
    await settle()
  }

  async function newEvent() {
    await mountApp('/calendar?view=week')
    await until(() => document.querySelector('[data-testid="calendar-new-event"]') !== null)
    await click('calendar-new-event')
  }

  it('is saved with the profile', async () => {
    await mountApp('/settings/profile')
    expect(spaces(byTestId('profile-time-format').textContent!)).toContain(
      'Same as language (2:30 PM)',
    )
    byTestId('profile-time-format').dispatchEvent(
      new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }),
    )
    await settle()
    const option = [...document.querySelectorAll<HTMLElement>('[role="option"]')].find((o) =>
      o.textContent?.includes('24-hour (14:30)'),
    )!
    option.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }))
    await settle()
    await submit('profile-form')
    expect(mockAuth.user.timeFormat).toBe('24h')
  })

  it('leaves the time fields to the browser without a chosen clock', async () => {
    await newEvent()
    expect(input('event-start-time').type).toBe('time')
  })

  it('shows and reads times of the event form on the chosen clock', async () => {
    resetMockAuth({ user: { timeFormat: '24h' } })
    await newEvent()
    expect(input('event-start-time').type).toBe('text')
    await enter('event-start-time', '930')
    expect(input('event-start-time').value).toBe('09:30')
    await enter('event-end-time', '2:15 pm')
    expect(input('event-end-time').value).toBe('14:15')
  })

  it('keeps a text that is not a time and asks to correct it', async () => {
    resetMockAuth({ user: { timeFormat: '24h' } })
    await newEvent()
    await enter('event-end-time', '25:00')
    await click('event-save')
    expect(input('event-end-time').value).toBe('25:00')
    expect(input('event-end-time').getAttribute('aria-invalid')).toBe('true')
    expect(byTestId('event-dialog').textContent).toContain('Enter a time, for example 14:30.')

    await enter('event-end-time', '23')
    expect(input('event-end-time').value).toBe('23:00')
    expect(byTestId('event-dialog').textContent).not.toContain('Enter a time')
  })
})
