import { afterEach, describe, expect, it } from 'vitest'
import {
  mockApprovals,
  mockCalendar,
  mockGroup,
  mockReadOnlyCalendar,
  mockWebImport,
  mockWebImports,
} from '@scalendarplus/api-client/mocks'
import { intervalText, runErrorText, whenText } from '@/lib/importText'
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
  resetDom()
})

const text = (element: Element | null) => element?.textContent?.replace(/\s+/g, ' ').trim() ?? ''
const [created, updated, cancelled] = mockApprovals as [
  (typeof mockApprovals)[0],
  (typeof mockApprovals)[0],
  (typeof mockApprovals)[0],
]

function recordMutations() {
  const requests: { call: string; ifMatch: string | null; body: unknown }[] = []
  server.events.on('request:start', async ({ request }) => {
    if (request.method === 'GET') return
    const raw = await request.clone().text()
    requests.push({
      call: `${request.method} ${new URL(request.url).pathname}`,
      ifMatch: request.headers.get('If-Match'),
      body: raw ? JSON.parse(raw) : null,
    })
  })
  return requests
}

async function choose(testid: string, label: string) {
  byTestId(testid).dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }))
  await settle()
  const options = [...document.querySelectorAll<HTMLElement>('[role="option"]')]
  const option = options.find((o) => text(o) === label)
  if (!option) throw new Error(`No option ${label} in ${options.map(text).join(', ')}`)
  option.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }))
  await settle()
}

/** Toggles a `UiCheckbox` (its test id is on the wrapper). */
async function check(testid: string) {
  byTestId(testid).querySelector<HTMLElement>('[role="checkbox"]')!.click()
  await settle()
}

async function settingsPage(id = mockCalendar.id) {
  await mountApp(`/calendars/${id}/settings`)
  await until(() => queryTestId('calendar-settings-title') !== null)
}

async function approvalsPage(query = '') {
  const app = await mountApp(`/approvals${query}`)
  await until(() => queryTestId('approvals') !== null || queryTestId('approvals-empty') !== null)
  return app
}

describe('import texts', () => {
  const t = (key: string, named?: Record<string, unknown>) =>
    named ? `${key} ${JSON.stringify(named)}` : key

  it('names intervals and unknown run errors', () => {
    expect(intervalText(t, 24)).toBe('imports.interval.daily')
    expect(intervalText(t, 672)).toBe('imports.interval.days {"n":28}')
    expect(intervalText(t, 36)).toBe('imports.interval.hours {"n":36}')
    expect(runErrorText(t, 'too_large')).toBe('imports.runErrors.too_large')
    expect(runErrorText(t, 'from_the_future')).toBe('imports.runErrors.internal')
  })

  it('shows times as on the page and all-day ends inclusively', () => {
    expect(whenText(created.proposed, 'en-GB')).toMatch(/14 Nov 2026.*15:00.*17:00/)
    const days = whenText(cancelled.proposed, 'en-GB')
    expect(days).toContain('28')
    expect(days).toContain('29')
    expect(days).not.toContain('30')
  })
})

describe('imports of a calendar', () => {
  it('lists imports with state, approvers and the link to waiting entries', async () => {
    await settingsPage()
    await until(() => queryTestId('imports') !== null)
    const row = text(byTestId(`import-${mockWebImport.id}`))
    expect(row).toContain('League fixtures')
    expect(row).toContain('Every week')
    expect(row).toContain('3 entries found')
    expect(row).toContain('or a calendar manager')
    expect(byTestId('import-pending').getAttribute('href')).toBe(
      `/approvals?source=${mockWebImport.id}`,
    )
  })

  it('is only there for managers', async () => {
    await settingsPage(mockReadOnlyCalendar.id)
    expect(queryTestId('import-add')).toBeNull()
  })

  it('adds an import with a group and a person as approvers', async () => {
    await settingsPage()
    await until(() => queryTestId('imports') !== null)
    const requests = recordMutations()
    await click('import-add')
    await until(() => queryTestId('approver-add') !== null)
    expect((byTestId('import-submit') as HTMLButtonElement).disabled).toBe(true)

    await type('import-url', 'https://club.example.test/events')
    await choose('approver-add', `Group: ${mockGroup.name}`)
    await choose(`approver-role-${mockGroup.id}`, 'Admin and above')
    await choose('approver-add', 'Max')
    await check('import-terms')
    await submit('import-form-element')

    expect(requests).toHaveLength(1)
    expect(requests[0]!.call).toBe(`POST /api/v1/calendars/${mockCalendar.id}/web-imports`)
    expect(requests[0]!.body).toMatchObject({
      url: 'https://club.example.test/events',
      intervalHours: 168,
      approval: 'always',
      termsAccepted: true,
      approvers: [
        { principal: { type: 'group', id: mockGroup.id, minRole: 'admin' }, notify: true },
        { principal: { type: 'user', minRole: null }, notify: true },
      ],
    })
    expect(mockWebImports.imports).toHaveLength(2)
    expect(text(byTestId('imports'))).toContain('club.example.test')
  })

  it('shows field errors of the server', async () => {
    await settingsPage()
    await until(() => queryTestId('imports') !== null)
    await click('import-add')
    await type('import-url', 'http://10.0.0.1/')
    await check('import-terms')
    await submit('import-form-element')
    expect(text(byTestId('import-dialog'))).toContain('Use the public address of a web page.')
  })

  it('edits, pauses and deletes with If-Match', async () => {
    await settingsPage()
    await until(() => queryTestId('imports') !== null)
    const requests = recordMutations()
    await click('import-edit')
    await type('import-name', 'Fixtures')
    await submit('import-form-element')
    await click('import-pause')
    expect(queryTestId('import-resume')).not.toBeNull()
    await click('import-delete')
    await click('import-delete-submit')
    expect(queryTestId('imports-empty')).not.toBeNull()

    const path = `/api/v1/web-imports/${mockWebImport.id}`
    expect(requests.map((r) => r.call)).toEqual([
      `PATCH ${path}`,
      `PATCH ${path}`,
      `DELETE ${path}`,
    ])
    expect(requests[0]!.ifMatch).toBe(mockWebImport.etag)
    expect(requests[0]!.body).toMatchObject({
      name: 'Fixtures',
      approvers: [{ principal: { type: 'group', id: mockGroup.id, minRole: 'admin' } }],
    })
    expect(requests.every((r) => r.ifMatch)).toBe(true)
  })
})

describe('approvals', () => {
  it('shows new, changed and vanished entries', async () => {
    await approvalsPage()
    const first = text(byTestId(`approval-${created.id}`))
    expect(first).toContain('New')
    expect(first).toContain('Possibly already in the calendar')
    const second = byTestId(`approval-${updated.id}`)
    expect(text(second.querySelector('del'))).toMatch(/3:00.*5:00/)
    expect(text(second.querySelector('ins'))).toMatch(/6:00.*8:00/)
    expect(text(second)).toContain('was not sure')
    expect(text(byTestId(`approval-${cancelled.id}`))).toContain('no longer lists this event')
    expect(text(byTestId('approvals-count'))).toContain('3')
  })

  it('accepts one entry and rejects the rest by selection', async () => {
    await approvalsPage()
    const requests = recordMutations()
    await click(`approval-accept-${created.id}`)
    expect(queryTestId(`approval-${created.id}`)).toBeNull()
    expect(text(byTestId('approvals-count'))).toContain('2')
    await check('approvals-select-all')
    await click('approvals-reject-selected')
    expect(queryTestId('approvals-empty')).not.toBeNull()
    expect(queryTestId('approvals-count')).toBeNull()
    expect(requests.map((r) => r.body)).toEqual([
      { ids: [created.id], decision: 'accept' },
      { ids: [updated.id, cancelled.id], decision: 'reject' },
    ])
  })

  it('says when an entry was already decided by someone else', async () => {
    await approvalsPage()
    mockWebImports.approvals = mockWebImports.approvals.filter((a) => a.id !== created.id)
    await click(`approval-accept-${created.id}`)
    expect(text(document.body)).toContain('1 entry could not be decided')
    expect(queryTestId(`approval-${created.id}`)).toBeNull()
  })

  it('corrects an entry and sends only changed times', async () => {
    await approvalsPage()
    const requests = recordMutations()
    await click(`approval-edit-${created.id}`)
    await type('approval-title', 'Lions – Tigers (derby)')
    await submit('approval-form-element')
    await click(`approval-edit-${created.id}`)
    await type('approval-start-date', '2026-11-15')
    await type('approval-end-date', '2026-11-15')
    await submit('approval-form-element')

    expect(requests[0]!.ifMatch).toBe(created.etag)
    expect(requests[0]!.body).toEqual({
      title: 'Lions – Tigers (derby)',
      location: 'Stadium North',
      description: 'League match, round 12',
    })
    expect(requests[1]!.body).toMatchObject({
      start: { dateTime: '2026-11-15T15:00:00', timeZone: 'Europe/Berlin' },
    })
    expect(text(byTestId(`approval-${created.id}`))).toContain('edited')
  })

  it('filters by the import of a mail link', async () => {
    const { router } = await approvalsPage('?source=0192f2c4-0000-7000-8000-000000000799')
    expect(queryTestId('approvals-empty')).not.toBeNull()
    byTestId('approvals-filter').querySelector('button')!.click()
    await until(() => queryTestId('approvals') !== null)
    expect(router.currentRoute.value.fullPath).toBe('/approvals')
  })
})
