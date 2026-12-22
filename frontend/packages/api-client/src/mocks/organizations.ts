import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import { mockAuth, mockProblem, mockUser } from './auth'
import { mockBilling } from './billing'
import { mockEntitlements } from './entitlements'
import { mockGroups } from './groups'

type ErrorCode = components['schemas']['ErrorCode']
type Organization = components['schemas']['OrganizationResponse']
type Member = components['schemas']['OrganizationMemberResponse']
type Group = components['schemas']['OrganizationGroupResponse']
type Billing = components['schemas']['BillingResponse']

const createdAt = '2026-10-01T08:00:00Z'

/** An organization with a Team subscription; the mock user owns it, Adam is an admin. */
export const mockOrganization: Omit<Organization, 'myRole' | 'memberCount'> = {
  id: '0192f2c4-0000-7000-8000-000000000601',
  name: 'Lions Association',
  plan: 'team',
  createdAt,
}

/** A group it pays for that the mock user is not in. */
export const mockOrganizationGroup: Group = {
  id: '0192f2c4-0000-7000-8000-000000000611',
  name: 'Lions Juniors',
  memberCount: 21,
  frozen: false,
}

const teamBilling: Billing = {
  subscription: {
    plan: 'team',
    interval: 'year',
    status: 'active',
    seats: 5,
    currentPeriodEnd: '2027-10-01T08:00:00Z',
    cancelAt: null,
  },
  checkoutAvailable: false,
  portalAvailable: true,
  grant: null,
  branding: {
    ...mockBilling.branding,
    active: true,
    status: 'active',
    currentPeriodEnd: '2026-11-01T08:00:00Z',
  },
}
const noBilling: Billing = {
  subscription: null,
  checkoutAvailable: true,
  portalAvailable: false,
  grant: null,
  branding: mockBilling.branding,
}

interface OrganizationRecord {
  organization: Omit<Organization, 'myRole' | 'memberCount'>
  members: Member[]
  groups: Group[]
  version: number
}

export interface MockOrganizationsState {
  /** Whether the instance sells Team. */
  canCreate: boolean
  organizations: OrganizationRecord[]
}

const initialState = (): MockOrganizationsState => ({
  canCreate: true,
  organizations: [
    {
      organization: { ...mockOrganization },
      members: [
        {
          userId: mockUser.id,
          displayName: 'Mia',
          email: mockUser.email,
          role: 'owner',
          joinedAt: createdAt,
        },
        {
          userId: '0192f2c4-0000-7000-8000-000000000002',
          displayName: 'Adam',
          email: 'adam@example.test',
          role: 'admin',
          joinedAt: createdAt,
        },
      ],
      groups: [{ ...mockOrganizationGroup }],
      version: 1,
    },
  ],
})

/** Mutable organizations of the mocks (reset per test with {@link resetMockOrganizations}). */
export const mockOrganizations: MockOrganizationsState = initialState()

export function resetMockOrganizations(): void {
  Object.assign(mockOrganizations, initialState())
}

const roles = ['member', 'admin', 'owner']
const etag = (record: OrganizationRecord) =>
  `"org-${record.organization.id.slice(-4)}-${record.version}"`

/** Stateful handlers for `/orgs*` (rules as in api.md "Organizations"). */
export function organizationHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  const status: Partial<Record<ErrorCode, 402 | 403 | 404 | 409 | 412>> = {
    feature_not_in_plan: 402,
    insufficient_permission: 403,
    conflict: 409,
    last_owner: 409,
    precondition_failed: 412,
  }
  const fail = (code: ErrorCode, id: string, extras: Record<string, unknown> = {}) => {
    const value = status[code] ?? 404
    return [mockProblem(code, value, `/api/v1/orgs/${id}`, extras), { status: value }] as const
  }
  const me = () => mockAuth.user.id
  const roleIn = (record: OrganizationRecord) =>
    record.members.find((member) => member.userId === me())?.role
  const view = (record: OrganizationRecord): Organization => ({
    ...record.organization,
    myRole: roleIn(record) ?? 'member',
    memberCount: record.members.length,
  })

  /** The organization if the mock user has at least `role` in it, else the problem. */
  function load(id: string, role: string) {
    const record = mockOrganizations.organizations.find((o) => o.organization.id === id)
    const mine = record && roleIn(record)
    if (!record || !mine) return { record: null, error: fail('not_found', id) }
    if (roles.indexOf(mine) < roles.indexOf(role)) {
      return { record: null, error: fail('insufficient_permission', id) }
    }
    return { record, error: null }
  }
  const page = (id: string, query: string) => ({
    url: `${location.origin}/organizations/${id}${query}`,
  })
  const keepsOwner = (record: OrganizationRecord, userId: string) =>
    record.members.some((member) => member.role === 'owner' && member.userId !== userId)

  return [
    http.get('/api/v1/orgs', ({ response }) =>
      response(200).json({
        items: mockOrganizations.organizations.filter(roleIn).map(view),
        canCreate: mockOrganizations.canCreate,
      }),
    ),
    http.post('/api/v1/orgs', async ({ request, response }) => {
      const { name } = await request.json()
      const record: OrganizationRecord = {
        organization: { id: crypto.randomUUID(), name: name.trim(), plan: 'free', createdAt },
        members: [
          {
            userId: me(),
            displayName: mockAuth.user.displayName,
            email: mockAuth.user.email,
            role: 'owner',
            joinedAt: createdAt,
          },
        ],
        groups: [],
        version: 1,
      }
      mockOrganizations.organizations.push(record)
      return response(201).json(view(record), { headers: { ETag: etag(record) } })
    }),
    http.get('/api/v1/orgs/{id}', ({ params, response }) => {
      const { record, error } = load(params.id, 'member')
      if (!record) return response('default').json(...error)
      return response(200).json(view(record), { headers: { ETag: etag(record) } })
    }),
    http.patch('/api/v1/orgs/{id}', async ({ params, request, response }) => {
      const { record, error } = load(params.id, 'owner')
      if (!record) return response('default').json(...error)
      const ifMatch = request.headers.get('If-Match')
      if (ifMatch !== '*' && ifMatch !== etag(record)) {
        return response('default').json(...fail('precondition_failed', params.id))
      }
      record.organization.name = (await request.json()).name.trim()
      record.version += 1
      return response(200).json(view(record), { headers: { ETag: etag(record) } })
    }),
    http.delete('/api/v1/orgs/{id}', ({ params, response }) => {
      const { record, error } = load(params.id, 'owner')
      if (!record) return response('default').json(...error)
      if (record.groups.length > 0 || record.organization.plan === 'team') {
        return response('default').json(...fail('conflict', params.id))
      }
      mockOrganizations.organizations = mockOrganizations.organizations.filter((o) => o !== record)
      return response(204).empty()
    }),
    http.get('/api/v1/orgs/{id}/members', ({ params, response }) => {
      const { record, error } = load(params.id, 'member')
      if (!record) return response('default').json(...error)
      const emails = roleIn(record) !== 'member'
      return response(200).json({
        items: record.members
          .map((member) => (emails ? member : { ...member, email: null }))
          .sort((a, b) => roles.indexOf(b.role) - roles.indexOf(a.role)),
      })
    }),
    http.put('/api/v1/orgs/{id}/members/{userId}', async ({ params, request, response }) => {
      const { record, error } = load(params.id, 'member')
      if (!record) return response('default').json(...error)
      const { role } = await request.json()
      if (role !== 'owner' && !keepsOwner(record, params.userId)) {
        return response('default').json(...fail('last_owner', params.id))
      }
      const member = record.members.find((m) => m.userId === params.userId)
      const person = mockGroups.groups
        .flatMap((group) => group.members)
        .find((m) => m.userId === params.userId)
      if (member) member.role = role
      else if (person) {
        const { userId, displayName, email } = person
        record.members.push({ userId, displayName, email, role, joinedAt: createdAt })
      }
      return response(204).empty()
    }),
    http.delete('/api/v1/orgs/{id}/members/{userId}', ({ params, response }) => {
      const { record, error } = load(params.id, 'member')
      if (!record) return response('default').json(...error)
      if (!keepsOwner(record, params.userId)) {
        return response('default').json(...fail('last_owner', params.id))
      }
      record.members = record.members.filter((member) => member.userId !== params.userId)
      return response(204).empty()
    }),
    http.get('/api/v1/orgs/{id}/groups', ({ params, response }) => {
      const { record, error } = load(params.id, 'admin')
      if (!record) return response('default').json(...error)
      return response(200).json({ items: record.groups })
    }),
    http.put('/api/v1/orgs/{id}/groups/{groupId}', ({ params, response }) => {
      const { record, error } = load(params.id, 'admin')
      if (!record) return response('default').json(...error)
      if (record.organization.plan === 'free') {
        return response('default').json(
          ...fail('feature_not_in_plan', params.id, { feature: 'organizations', plan: 'free' }),
        )
      }
      const group = mockGroups.groups.find((g) => g.id === params.groupId)
      if (!group) return response('default').json(...fail('not_found', params.id))
      group.organizationId = record.organization.id
      record.groups.push({
        id: group.id,
        name: group.name,
        memberCount: group.members.length,
        frozen: group.frozen,
      })
      return response(204).empty()
    }),
    http.delete('/api/v1/orgs/{id}/groups/{groupId}', ({ params, response }) => {
      const { record, error } = load(params.id, 'admin')
      if (!record) return response('default').json(...error)
      record.groups = record.groups.filter((group) => group.id !== params.groupId)
      const group = mockGroups.groups.find((g) => g.id === params.groupId)
      if (group) group.organizationId = null
      return response(204).empty()
    }),
    http.get('/api/v1/orgs/{id}/entitlements', ({ params, response }) => {
      const { record, error } = load(params.id, 'admin')
      if (!record) return response('default').json(...error)
      const team = record.organization.plan === 'team'
      return response(200).json({
        plan: record.organization.plan,
        trialEndsAt: null,
        limits: team
          ? {
              ownedCalendars: 300,
              ownedGroups: null,
              membersPerGroup: 1000,
              eventsWithOverrides: null,
              overridesPerEvent: 100,
              icsSubscriptions: 100,
              minIcsSyncMinutes: 15,
              historyDays: 1095,
              editors: null,
            }
          : { ...mockEntitlements.limits, ownedCalendars: 3, ownedGroups: 1, membersPerGroup: 15 },
        usage: {
          ownedCalendars: record.groups.length * 2,
          ownedGroups: record.groups.length,
          eventsWithOverrides: record.groups.length * 7,
          eventsWithOverridesByCreator: [],
          membersPerGroup: record.groups.map((group) => ({
            groupId: group.id,
            name: group.name,
            members: group.memberCount,
          })),
          editors: record.groups.length * 5,
          readers: record.groups.length * 16,
          seats: Math.max(3, record.groups.length * 5),
        },
      })
    }),
    http.get('/api/v1/orgs/{id}/subscription', ({ params, response }) => {
      const { record, error } = load(params.id, 'owner')
      if (!record) return response('default').json(...error)
      return response(200).json(record.organization.plan === 'team' ? teamBilling : noBilling)
    }),
    // The hosted pages are the app itself. Unlike in billing.ts the plan starts at once, so that
    // the way from a new organization to its first group can be tried.
    http.post('/api/v1/orgs/{id}/checkout-session', ({ params, response }) => {
      const { record, error } = load(params.id, 'owner')
      if (!record) return response('default').json(...error)
      record.organization.plan = 'team'
      return response(200).json(page(params.id, '?checkout=success'))
    }),
    http.post('/api/v1/orgs/{id}/branding/checkout-session', ({ params, response }) => {
      const { record, error } = load(params.id, 'owner')
      if (!record) return response('default').json(...error)
      return response(200).json(page(params.id, '?checkout=branding'))
    }),
    http.post('/api/v1/orgs/{id}/portal-session', ({ params, response }) => {
      const { record, error } = load(params.id, 'owner')
      if (!record) return response('default').json(...error)
      return response(200).json(page(params.id, ''))
    }),
  ]
}
