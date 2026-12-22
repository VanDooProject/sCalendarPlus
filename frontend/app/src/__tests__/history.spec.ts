import { afterEach, describe, expect, it } from 'vitest'
import { http, mockCalendar, mockGroup, mockHistory } from '@scalenderplus/api-client/mocks'
import { actionLabel, actorLabel, historyLines, valueText, type HistoryEntry } from '@/lib/history'
import en from '../locales/en.json?raw'
import { byTestId, click, mountApp, queryTestId, resetDom, settle, until } from './app'
import { useMockApi } from './msw'

const server = useMockApi()
afterEach(resetDom)

const text = (id: string) => byTestId(id).textContent?.replace(/\s+/g, ' ').trim() ?? ''
const entries = () =>
  [...document.querySelectorAll('[data-testid="history-entry"]')].map(
    (e) => e.textContent?.replace(/\s+/g, ' ').trim() ?? '',
  )

const messages = JSON.parse(en) as Record<string, unknown>
/** Messages from the raw file; a missing key fails the test. */
const t = (key: string, named: Record<string, unknown> = {}) => {
  const message = key
    .split('.')
    .reduce<unknown>((at, part) => (at as Record<string, unknown> | undefined)?.[part], messages)
  if (typeof message !== 'string') throw new Error(`No message ${key}`)
  return message.replace(/\{(\w+)\}/g, (_, name: string) => String(named[name]))
}

const mia = '0192f2c4-0000-7000-8000-000000000001'
const lions = '0192f2c4-0000-7000-8000-000000000101'
const ctx = { t, locale: 'en', names: { [mia]: 'Mia', [lions]: 'Lions' } }
const entry = (action: string, changes: HistoryEntry['changes']): HistoryEntry => ({
  id: mia,
  at: '2026-11-01T10:00:00Z',
  action,
  actor: { kind: 'user', userId: mia, name: 'Mia' },
  resourceType: 'event',
  resourceId: mia,
  title: null,
  changes,
})

describe('history texts', () => {
  it('names the actor', () => {
    expect(actorLabel(t, { kind: 'user', userId: mia, name: 'Mia' })).toBe('Mia')
    expect(actorLabel(t, { kind: 'user', userId: mia, name: null })).toBe('Deleted account')
    expect(actorLabel(t, { kind: 'system', userId: null, name: null })).toBe('System')
  })

  it('knows a plain text for actions it does not know', () => {
    expect(actionLabel(t, 'event.moved')).toBe('Event moved here')
    expect(actionLabel(t, 'event.something_new')).toBe('Changed')
  })

  it.each([
    [
      'overrides',
      `user:${mia} → none\ngroup:${lions}[admin] → edit`,
      'Mia: Hidden, Lions (Admin and above): Can edit',
    ],
    ['principal', 'user:0192f2c4-0000-7000-8000-000000000077', 'Someone'],
    ['userId', '0192f2c4-0000-7000-8000-000000000077', 'Deleted account'],
    ['times.start', '2026-11-02T18:00:00', 'Nov 2, 2026, 6:00 PM'],
    ['times.start', '2026-11-02', 'Nov 2, 2026'],
    ['recurrence', 'RRULE:FREQ=WEEKLY;COUNT=8 EXDATE:2026-11-09T18:00:00', 'Weekly, 8 times'],
    ['aclRelevant.creatorsManageOwnEvents', 'false', 'no'],
    ['memberListVisibility', 'members_and_above', 'members, admins and owners'],
    ['level', 'contribute', 'Add events'],
    ['title', null, 'not set'],
  ])('shows %s "%s" as "%s"', (field, value, expected) => {
    expect(valueText(ctx, field, value).replace(/\u202f/g, ' ')).toBe(expected)
  })

  it('tells what a change is about from what changed, and leaves unknown fields out', () => {
    expect(
      historyLines(
        ctx,
        entry('group.member.role_changed', [
          { field: 'userId', before: mia, after: mia },
          { field: 'role', before: 'viewer', after: 'member' },
          { field: 'internal', before: '1', after: '2' },
        ]),
      ),
    ).toEqual([
      { label: 'Person', value: 'Mia' },
      { label: 'Role', before: 'Viewer', after: 'Member' },
    ])
    expect(
      historyLines(
        ctx,
        entry('calendar.grant.removed', [{ field: 'level', before: 'read', after: null }]),
      ),
    ).toEqual([{ label: 'Access', value: 'View' }])
  })
})

describe('history view', () => {
  it('lists the changes of a calendar with those of its events', async () => {
    await mountApp(`/calendars/${mockCalendar.id}/settings`)
    await until(() => entries().length > 0)
    expect(entries()).toHaveLength(5)
    expect(entries()[1]).toContain('Event changed: Training')
    expect(entries()[1]).toMatch(/Location ?before: Pitch 1 → ?now: Pitch 2/)
    expect(entries()[3]).toMatch(/With ?Eve/)
    expect(text('history-limit')).toBe('The history goes back 365 days.')
    expect(queryTestId('history-upgrade')).toBeNull()
  })

  it('loads older pages and offers Pro at the end of the Free history', async () => {
    const [first, ...rest] = mockHistory.calendar.items
    server.use(
      http.get('/api/v1/audit', ({ query, response }) =>
        response(200).json({
          ...mockHistory.calendar,
          plan: 'free',
          historyDays: 7,
          items: query.get('cursor') ? rest : [first!],
          nextCursor: query.get('cursor') ? null : 'next',
        }),
      ),
    )
    await mountApp(`/calendars/${mockCalendar.id}/settings`)
    await until(() => entries().length === 1)
    expect(queryTestId('history-limit')).toBeNull()
    await click('history-more')
    await until(() => entries().length === 5)
    expect(byTestId('history-upgrade').getAttribute('href')).toBe('/settings/billing')
  })

  it('does not offer an upgrade for somebody else’s plan, and says when there is nothing', async () => {
    server.use(
      http.get('/api/v1/audit', ({ response }) =>
        response(200).json({
          ...mockHistory.group,
          items: [],
          plan: 'free',
          historyDays: 7,
          canUpgrade: false,
        }),
      ),
    )
    await mountApp(`/groups/${mockGroup.id}/settings`)
    await until(() => queryTestId('history-limit') !== null)
    expect(text('history-group')).toContain('No changes in this period.')
    expect(queryTestId('history-upgrade')).toBeNull()
  })

  it('shows an error with a way to try again', async () => {
    server.use(
      http.get('/api/v1/audit', ({ response }) =>
        response.untyped(
          new Response(JSON.stringify({ code: 'internal_error', status: 500 }), {
            status: 500,
            headers: { 'Content-Type': 'application/problem+json' },
          }),
        ),
      ),
    )
    await mountApp(`/calendars/${mockCalendar.id}/settings`)
    await until(() => queryTestId('history-calendar')?.textContent?.includes('Try again') ?? false)
    await settle()
    expect(entries()).toEqual([])
  })
})
