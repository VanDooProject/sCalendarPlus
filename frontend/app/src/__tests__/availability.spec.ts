import { Temporal } from 'temporal-polyfill'
import { afterEach, describe, expect, it } from 'vitest'
import {
  mockCalendars,
  mockEvent,
  mockGroup,
  mockGroups,
  mockMembers,
  mockPersonalCalendar,
  mockUser,
} from '@scalenderplus/api-client/mocks'
import { daySegments, mergeBusy } from '@/lib/availability'
import { conflictCalendarIds, conflictingEvents, formWindow } from '@/lib/eventConflicts'
import { newEventValues, type EventFormValues } from '@/lib/eventForm'
import { byTestId, click, mountApp, queryTestId, resetDom, until } from './app'
import { useMockApi } from './msw'

const server = useMockApi()
afterEach(() => {
  server.events.removeAllListeners()
  resetDom()
})

const berlin = 'Europe/Berlin'
const text = (element: Element | null) => element?.textContent?.replace(/\s+/g, ' ').trim() ?? ''
const block = (start: string, end: string) => ({ start, end })

describe('busy blocks', () => {
  it('cuts blocks to the days of the zone', () => {
    // 22:00 to 02:00 in Berlin.
    const busy = [block('2026-11-02T21:00:00Z', '2026-11-03T01:00:00Z')]
    const monday = daySegments(busy, Temporal.PlainDate.from('2026-11-02'), berlin)
    expect(monday).toHaveLength(1)
    expect(monday[0]!.left).toBeCloseTo((22 / 24) * 100)
    expect(monday[0]!.width).toBeCloseTo((2 / 24) * 100)
    const tuesday = daySegments(busy, Temporal.PlainDate.from('2026-11-03'), berlin)
    expect(tuesday[0]!.left).toBe(0)
    expect(daySegments(busy, Temporal.PlainDate.from('2026-11-04'), berlin)).toEqual([])
  })

  it('fills a day of 23 hours', () => {
    const day = Temporal.PlainDate.from('2027-03-28')
    const [segment] = daySegments(
      [block('2027-03-27T00:00:00Z', '2027-03-30T00:00:00Z')],
      day,
      berlin,
    )
    expect(segment).toMatchObject({ left: 0, width: 100 })
    expect(segment!.end.getTime() - segment!.start.getTime()).toBe(23 * 3_600_000)
  })

  it('merges the blocks of several people', () => {
    expect(
      mergeBusy([
        [block('2026-11-02T08:00:00Z', '2026-11-02T09:00:00Z')],
        [
          block('2026-11-02T08:30:00Z', '2026-11-02T10:00:00Z'),
          block('2026-11-02T12:00:00Z', '2026-11-02T13:00:00Z'),
        ],
      ]),
    ).toEqual([
      block('2026-11-02T08:00:00.000Z', '2026-11-02T10:00:00.000Z'),
      block('2026-11-02T12:00:00.000Z', '2026-11-02T13:00:00.000Z'),
    ])
  })
})

describe('conflicts', () => {
  const values = (over: Partial<EventFormValues> = {}): EventFormValues => ({
    ...newEventValues({
      calendarId: mockPersonalCalendar.id,
      timeZone: 'America/New_York',
      start: '2026-11-02T09:00',
      allDay: false,
    }),
    ...over,
  })

  it('takes timed events in their zone and all-day events in mine', () => {
    expect(formWindow(values(), berlin)).toEqual({
      from: '2026-11-02T14:00:00Z',
      to: '2026-11-02T15:00:00Z',
    })
    expect(formWindow(values({ allDay: true, endDate: '2026-11-03' }), berlin)).toEqual({
      from: '2026-11-01T23:00:00Z',
      to: '2026-11-03T23:00:00Z',
    })
  })

  it('has no window for an incomplete or reversed time', () => {
    expect(formWindow(values({ startTime: '' }), berlin)).toBeNull()
    expect(formWindow(values({ startDate: '', endDate: '' }), berlin)).toBeNull()
    expect(formWindow(values({ endTime: '08:00' }), berlin)).toBeNull()
  })

  it('checks my own calendars and the target', () => {
    const own = { ...mockPersonalCalendar, owner: { type: 'user', id: mockUser.id } }
    const other = { ...own, id: 'other', owner: { type: 'user', id: 'somebody' } }
    const team = { ...own, id: 'team', owner: { type: 'group', id: mockGroup.id } }
    expect(conflictCalendarIds([own, other, team], mockUser.id, 'team')).toEqual(
      [own.id, 'team'].sort(),
    )
    expect(conflictCalendarIds([own], mockUser.id, own.id)).toEqual([own.id])
  })

  it('ignores the edited event, free and cancelled ones', () => {
    const event = (id: string, over = {}) => ({ ...mockEvent, id, ...over })
    expect(
      conflictingEvents(
        [
          event('edited'),
          event('free', { transparency: 'transparent' }),
          event('cancelled', { status: 'cancelled' }),
          event('clash'),
        ],
        'edited',
      ).map((e) => e.id),
    ).toEqual(['clash'])
  })
})

describe('availability of a group', () => {
  const [mia, adam, max] = mockMembers.map((m) => m.userId) as [string, string, string]

  async function open(query = '') {
    const app = await mountApp(`/groups/${mockGroup.id}/availability${query}`)
    await until(() => queryTestId('availability-table') !== null)
    return app
  }

  it('shows busy times, and "unknown" instead of "free" for calendars I cannot see', async () => {
    await open()
    const own = byTestId(`availability-row-user:${mia}`)
    expect(own.querySelectorAll('[data-testid=busy-block]').length).toBeGreaterThan(0)
    expect(text(byTestId(`availability-row-user:${mia}`))).toContain('Busy:')
    expect(text(byTestId(`availability-row-user:${max}`))).toBe('MaxNot shared with you')
    expect(text(byTestId('availability-hint'))).toContain('not shared with you')
    // Only times: no event titles anywhere.
    for (const event of mockCalendars.events) {
      if (event.title) expect(text(byTestId('availability-table'))).not.toContain(event.title)
    }
    expect(queryTestId(`availability-row-user:${adam}`)).not.toBeNull()
  })

  it('steps by weeks through the URL', async () => {
    const { router } = await open('?date=2026-11-04')
    expect(text(byTestId('availability-title'))).toBe('November 2 – 8, 2026')
    await click('availability-next')
    expect(router.currentRoute.value.query.date).toBe('2026-11-11')
    expect(text(byTestId('availability-title'))).toBe('November 9 – 15, 2026')
  })

  it('still shows the group when the member list is hidden', async () => {
    const group = mockGroups.groups.find((g) => g.id === mockGroup.id)!
    group.memberListVisibility = 'members_and_above'
    group.members.find((m) => m.userId === mia)!.role = 'viewer'
    await open()
    expect(queryTestId(`availability-row-user:${mia}`)).toBeNull()
    expect(queryTestId(`availability-row-group:${mockGroup.id}`)).not.toBeNull()
    expect(document.body.textContent).toContain('can see the member list')
  })
})
