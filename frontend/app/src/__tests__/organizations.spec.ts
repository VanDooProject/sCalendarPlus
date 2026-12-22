import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  http,
  mockGroup,
  mockGroups,
  mockMembers,
  mockOrganization,
  mockOrganizationGroup,
  mockOrganizations,
  mockProblem,
  mockUser,
} from '@scalenderplus/api-client/mocks'
import { planOwnerOf } from '@/composables/paywall'
import { leaveTo } from '@/lib/leave'
import { canRemoveMember, rolesToGive } from '@/lib/organizations'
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

vi.mock('@/lib/leave', () => ({ leaveTo: vi.fn() }))

const server = useMockApi()
beforeEach(() => vi.mocked(leaveTo).mockClear())
afterEach(resetDom)

const text = (id: string) => byTestId(id).textContent?.replace(/\s+/g, ' ').trim() ?? ''
const adam = mockMembers[1]!
const record = () => mockOrganizations.organizations[0]!
const setMyRole = (role: string) => {
  record().members.find((member) => member.userId === mockUser.id)!.role = role
  record().members.find((member) => member.userId === adam.userId)!.role = 'owner'
}

async function choose(testid: string, label: string) {
  byTestId(testid).dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }))
  await settle()
  const option = [...document.querySelectorAll<HTMLElement>('[role="option"]')].find(
    (o) => o.textContent?.trim() === label,
  )
  if (!option) throw new Error(`No option ${label}`)
  option.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }))
  await settle()
}

async function openOrganization(query = '', id = mockOrganization.id) {
  const app = await mountApp(`/organizations/${id}${query}`)
  await until(() => queryTestId('organization-members') !== null)
  return app
}

describe('organization rules', () => {
  it('offers the roles the api accepts', () => {
    expect(rolesToGive('owner', 'member', false)).toEqual(['member', 'admin', 'owner'])
    expect(rolesToGive('admin', 'member', false)).toEqual(['member'])
    expect(rolesToGive('admin', 'admin', true)).toEqual(['member', 'admin'])
    expect(canRemoveMember('admin', 'member', false)).toBe(true)
    expect(canRemoveMember('admin', 'admin', false)).toBe(false)
    expect(canRemoveMember('member', 'member', true)).toBe(true)
    expect(canRemoveMember('member', 'member', false)).toBe(false)
  })

  it('names whose plan governs a group', () => {
    const group = { billingOwnerId: 'me', organizationId: null as string | null }
    expect(planOwnerOf(group, 'me')).toBe('me')
    expect(planOwnerOf(group, 'someone')).toBe('other')
    expect(planOwnerOf({ ...group, organizationId: 'org' }, 'me')).toBe('organization')
    expect(planOwnerOf(undefined, 'me')).toBe('other')
  })
})

describe('organization list', () => {
  it('has a tab only for members and where one can be created', async () => {
    mockOrganizations.canCreate = false
    mockOrganizations.organizations = []
    await mountApp('/settings/profile')
    expect(queryTestId('tab-organizations')).toBeNull()
  })

  it('creates an organization and opens it', async () => {
    const { router } = await mountApp('/settings/organizations')
    await until(() => queryTestId('organization-list') !== null)
    expect(text('organization-list')).toContain('Lions Association')
    await click('create-organization')
    await submit('create-organization-form')
    expect(mockOrganizations.organizations).toHaveLength(1)
    await type('organization-name', ' Riverside School ')
    await submit('create-organization-form')
    await until(() => queryTestId('organization-title') !== null)
    expect(text('organization-title')).toBe('Riverside School')
    expect(router.currentRoute.value.name).toBe('organization')
  })
})

describe('organization page', () => {
  it('shows the subscription, the usage, the groups and the members', async () => {
    await openOrganization()
    await until(() => queryTestId('billing-plan') !== null)
    expect(text('billing-plan')).toBe('Team')
    expect(text('organization-seats')).toBe('5 seats')
    expect(queryTestId('organization-seats-next')).toBeNull()
    expect(text('usage-editors')).toBe('5 (unlimited)')
    expect(text('usage-readers')).toContain('16 people')
    expect(text('usage-owned_groups')).toBe('1 (unlimited)')
    expect(text('organization-groups')).toContain('Lions Juniors')
    expect(text('organization-members')).toContain('Adam')
    await click('billing-portal')
    expect(leaveTo).toHaveBeenCalledOnce()
  })

  it('says when the seats in use differ from the subscription', async () => {
    record().groups.push({ ...mockOrganizationGroup, id: 'second', name: 'Second' })
    await openOrganization()
    await until(() => queryTestId('organization-seats-next') !== null)
    expect(text('organization-seats')).toBe('5 seats')
    expect(text('organization-seats-next')).toContain('10 seats are in use now')
  })

  it('sells Team per seat before it takes groups', async () => {
    record().organization.plan = 'free'
    record().groups = []
    const bodies: unknown[] = []
    server.use(
      http.post('/api/v1/orgs/{id}/checkout-session', async ({ request, response }) => {
        bodies.push(await request.json())
        return response(200).json({ url: 'https://pay.example.test/team' })
      }),
    )
    await openOrganization()
    await until(() => queryTestId('checkout-month') !== null)
    expect(text('checkout-month')).toBe('€8 per seat and month')
    expect(text('billing-plan-text')).toBe('No subscription yet.')
    expect(queryTestId('organization-needs-team')).not.toBeNull()
    expect(queryTestId('organization-add-group')).toBeNull()
    await click('checkout-month')
    expect(bodies).toEqual([{ interval: 'month' }])
    expect(leaveTo).toHaveBeenCalledWith('https://pay.example.test/team')
  })

  it('thanks after the checkout and drops the query', async () => {
    const { router } = await openOrganization('?checkout=success')
    await until(() => text('billing-returned').includes('Team is active'))
    expect(router.currentRoute.value.fullPath).toBe(`/organizations/${mockOrganization.id}`)
  })

  it('brings a group in and takes it out again', async () => {
    await openOrganization()
    await until(() => queryTestId('organization-add-group') !== null)
    await choose('organization-group-select', 'FC Lions')
    await submit('organization-add-group')
    const group = mockGroups.groups.find((g) => g.id === mockGroup.id)!
    expect(group.organizationId).toBe(mockOrganization.id)
    await until(() => queryTestId(`organization-group-${mockGroup.id}`) !== null)

    await click(`organization-group-remove-${mockOrganizationGroup.id}`)
    expect(text('confirm-dialog')).toContain('Take Lions Juniors out?')
    await click('confirm-submit')
    await until(() => queryTestId(`organization-group-${mockOrganizationGroup.id}`) === null)
  })

  it('adds a member and changes a role', async () => {
    await openOrganization()
    await until(() => queryTestId('organization-add-member') !== null)
    await choose('organization-member-select', 'Max')
    await submit('organization-add-member')
    await until(() => text('organization-members').includes('Max'))
    await choose(`organization-role-${adam.userId}`, 'Member')
    expect(record().members.find((m) => m.userId === adam.userId)?.role).toBe('member')
  })

  it('explains why the only owner cannot leave', async () => {
    await openOrganization()
    await click(`organization-remove-${mockUser.id}`)
    await click('confirm-submit')
    expect(text('confirm-dialog')).toContain('needs at least one owner')
  })

  it('lets a member leave and shows them only the members', async () => {
    setMyRole('member')
    const { router } = await openOrganization()
    expect(queryTestId('billing-plan')).toBeNull()
    expect(queryTestId('organization-groups')).toBeNull()
    expect(queryTestId('organization-form')).toBeNull()
    expect(text('organization-members')).not.toContain('adam@example.test')
    expect(queryTestId(`organization-remove-${adam.userId}`)).toBeNull()
    await click(`organization-remove-${mockUser.id}`)
    await click('confirm-submit')
    await until(() => router.currentRoute.value.name === 'settings-organizations')
  })

  it('hides the subscription from admins', async () => {
    setMyRole('admin')
    await openOrganization()
    await until(() => queryTestId('organization-groups') !== null)
    expect(queryTestId('billing-plan')).toBeNull()
    expect(queryTestId('usage-owned_groups')).not.toBeNull()
    expect(queryTestId('organization-delete')).toBeNull()
  })

  it('renames it, and says what stands in the way of deleting it', async () => {
    await openOrganization()
    await type('organization-rename', 'Lions Union')
    await submit('organization-form')
    await until(() => text('organization-title') === 'Lions Union')
    await click('organization-delete')
    await click('confirm-submit')
    expect(text('confirm-dialog')).toContain('Take all groups out first')
    record().organization.plan = 'free'
    record().groups = []
    await click('confirm-submit')
    await until(() => queryTestId('organization-title') === null)
    expect(mockOrganizations.organizations).toHaveLength(0)
  })

  it('says when there is no such organization', async () => {
    await mountApp('/organizations/0192f2c4-0000-7000-8000-000000000699')
    await until(() => queryTestId('organization-not-found') !== null)
  })
})

describe('groups of an organization', () => {
  it('names the organization in the group settings', async () => {
    mockGroups.groups.find((g) => g.id === mockGroup.id)!.organizationId = mockOrganization.id
    await mountApp(`/groups/${mockGroup.id}/settings`)
    await until(() => queryTestId('billing-organization') !== null)
    expect(text('billing-organization')).toBe('Lions Association')
  })

  it('sends nobody to their own billing page for its limits', async () => {
    mockGroups.groups.find((g) => g.id === mockGroup.id)!.organizationId = mockOrganization.id
    server.use(
      http.post('/api/v1/groups/{id}/invites', ({ response }) =>
        response('default').json(
          mockProblem('plan_limit_reached', 402, '/', {
            limit: { key: 'members_per_group', max: 15, used: 15 },
            plan: 'free',
            trialEndsAt: null,
          }),
          { status: 402 },
        ),
      ),
    )
    await mountApp(`/groups/${mockGroup.id}/invites`)
    await until(() => queryTestId('invite-link-form') !== null)
    await submit('invite-link-form')
    await until(() => queryTestId('paywall-dialog') !== null)
    expect(text('paywall-owner-only')).toContain("plan of the group's organization")
    expect(queryTestId('paywall-upgrade')).toBeNull()
  })
})
