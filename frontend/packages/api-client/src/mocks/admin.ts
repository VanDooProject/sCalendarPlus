import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import type { ErrorCode } from '../index'
import { mockAuth, mockProblem, mockUser } from './auth'

type AdminUser = components['schemas']['AdminUserResponse']
type AdminOrganization = components['schemas']['AdminOrganizationResponse']
type PlanGrant = components['schemas']['AdminPlanGrantResponse']
type AbuseReport = components['schemas']['AbuseReportResponse']
type FeatureFlag = components['schemas']['FeatureFlagResponse']

/** Mutable state of the admin console mocks (reset per test with {@link resetMockAdmin}). */
export interface MockAdminState {
  users: AdminUser[]
  organizations: AdminOrganization[]
  /** By user or organization id, newest first. */
  planGrants: Record<string, PlanGrant[]>
  /** Subjects with a paid subscription. */
  subscribed: string[]
  reports: AbuseReport[]
  features: FeatureFlag[]
}

/** The share link `POST /abuse-reports` knows; it also takes addresses of booking pages, any other is `not_found`. */
export const mockReportableUrl = 'https://app.example.test/ical/v1/s/mockReportable.ics'

const user = (n: number, displayName: string, email: string): AdminUser => ({
  id: `0192f2c4-0000-7000-8000-${String(900 + n).padStart(12, '0')}`,
  email,
  emailVerified: true,
  displayName,
  twoFactorEnabled: false,
  isAdmin: false,
  createdAt: `2026-10-${String(10 + n)}T08:00:00Z`,
  suspendedAt: null,
  suspensionReason: null,
})

/** The creator of the reported links. */
export const mockSpammer: AdminUser = user(2, 'Sam', 'sam@example.test')
export const mockSuspendedUser: AdminUser = {
  ...user(1, 'Tom', 'tom@example.test'),
  suspendedAt: '2026-10-15T09:00:00Z',
  suspensionReason: 'Spam calendars',
}

export const mockAdminOrganization: AdminOrganization = {
  id: '0192f2c4-0000-7000-8000-000000000920',
  name: 'Lions Association',
  memberCount: 3,
  groupCount: 2,
  createdAt: '2026-10-01T08:00:00Z',
}

const report = (n: number, reason: string, details: string | null): AbuseReport => ({
  id: `0192f2c4-0000-7000-8000-${String(950 + n).padStart(12, '0')}`,
  reason,
  details,
  reporterEmail: details ? 'rita@example.test' : null,
  createdAt: `2026-10-16T0${n}:00:00Z`,
  calendarName: 'Win a phone',
  linkLabel: 'Website',
  linkActive: true,
  bookingPage: null,
  creator: { id: mockSpammer.id, email: mockSpammer.email, displayName: mockSpammer.displayName },
  resolvedAt: null,
  resolution: null,
  note: null,
})

/** Two open reports about the same link. */
export const mockAbuseReport = report(1, 'phishing', 'Every event links to a fake bank.')
export const mockSecondAbuseReport = report(2, 'spam', null)
/** An open report about a booking page. */
export const mockPageAbuseReport: AbuseReport = {
  ...report(3, 'phishing', 'The form asks for card numbers.'),
  calendarName: 'Prizes',
  linkLabel: null,
  bookingPage: {
    id: '0192f2c4-0000-7000-8000-000000000960',
    title: 'Collect your prize',
    url: 'https://app.example.test/book/collect-your-prize',
  },
}

function seed(): MockAdminState {
  return {
    users: [
      { ...mockSpammer },
      { ...mockSuspendedUser },
      { ...user(0, mockUser.displayName, mockUser.email), id: mockUser.id, isAdmin: true },
    ],
    organizations: [{ ...mockAdminOrganization }],
    planGrants: {},
    subscribed: [],
    reports: [{ ...mockAbuseReport }, { ...mockSecondAbuseReport }, { ...mockPageAbuseReport }],
    features: ['sign_up', 'share_links', 'ics_import'].map((key) => ({
      key,
      enabled: key !== 'ics_import',
      locked: key === 'ics_import',
      updatedAt: null,
    })),
  }
}

export const mockAdmin: MockAdminState = seed()

const openAbout = (report: AbuseReport) =>
  mockAdmin.reports.filter((r) => !r.resolvedAt && r.bookingPage?.id === report.bookingPage?.id)

export function resetMockAdmin(): void {
  Object.assign(mockAdmin, seed())
}

/**
 * The admin console (`/api/v1/admin`) and public abuse reports like the api: 404 unless the session
 * user is an admin (`resetMockAuth({ user: { isAdmin: true, twoFactorEnabled: true } })`), 403
 * `two_factor_required` without two-factor authentication.
 */
export function adminHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  const problem = (code: ErrorCode, status: number, instance: string) =>
    new Response(JSON.stringify(mockProblem(code, status, instance)), {
      status,
      headers: { 'Content-Type': 'application/problem+json' },
    })
  const refused = (instance: string) => {
    if (!mockAuth.user.isAdmin) return problem('not_found', 404, instance)
    if (!mockAuth.user.twoFactorEnabled) return problem('two_factor_required', 403, instance)
    return null
  }
  const activeGrant = (id: string, addOn: string | null = null) =>
    mockAdmin.planGrants[id]?.find((g) => g.active && g.addOn === addOn)
  const revoke = (grant: PlanGrant) =>
    Object.assign(grant, { active: false, revokedAt: new Date().toISOString() })
  const find = (id: string) => mockAdmin.users.find((u) => u.id === id)

  return [
    http.post('/api/v1/abuse-reports', async ({ request, response }) => {
      const body = await request.json()
      if (body.url !== mockReportableUrl && !/\/book\/[a-z0-9-]+$/.test(body.url))
        return problem('not_found', 404, '/api/v1/abuse-reports')
      return response(202).empty()
    }),

    http.get('/api/v1/admin/overview', ({ response }) => {
      const no = refused('/api/v1/admin/overview')
      if (no) return no
      return response(200).json({
        users: mockAdmin.users.length,
        newUsers: 1,
        suspendedUsers: mockAdmin.users.filter((u) => u.suspendedAt).length,
        openAbuseReports: mockAdmin.reports.filter((r) => !r.resolvedAt).length,
      })
    }),

    http.get('/api/v1/admin/users', ({ query, response }) => {
      const no = refused('/api/v1/admin/users')
      if (no) return no
      const search = (query.get('search') ?? '').toLowerCase()
      return response(200).json({
        items: mockAdmin.users.filter(
          (u) =>
            `${u.email} ${u.displayName}`.toLowerCase().includes(search) &&
            (query.get('suspended') !== 'true' || u.suspendedAt),
        ),
        nextCursor: null,
      })
    }),

    http.get('/api/v1/admin/users/{id}', ({ params, response }) => {
      const instance = `/api/v1/admin/users/${params.id}`
      const no = refused(instance)
      if (no) return no
      const found = find(params.id)
      if (!found) return problem('not_found', 404, instance)
      return response(200).json({
        user: found,
        plan: activeGrant(params.id)?.plan ?? 'free',
        calendars: 2,
        ownedGroups: 0,
        memberships: 1,
        activeShareLinks: 1,
      })
    }),

    http.post('/api/v1/admin/users/{id}/suspend', async ({ params, request, response }) => {
      const instance = `/api/v1/admin/users/${params.id}/suspend`
      const no = refused(instance)
      if (no) return no
      const found = find(params.id)
      if (!found) return problem('not_found', 404, instance)
      if (found.isAdmin) return problem('conflict', 409, instance)
      const { reason } = await request.json()
      found.suspendedAt ??= new Date().toISOString()
      found.suspensionReason ??= reason
      return response(200).json(found)
    }),

    http.post('/api/v1/admin/users/{id}/unsuspend', ({ params, response }) => {
      const instance = `/api/v1/admin/users/${params.id}/unsuspend`
      const no = refused(instance)
      if (no) return no
      const found = find(params.id)
      if (!found) return problem('not_found', 404, instance)
      Object.assign(found, { suspendedAt: null, suspensionReason: null })
      return response(200).json(found)
    }),

    http.get('/api/v1/admin/organizations', ({ query, response }) => {
      const no = refused('/api/v1/admin/organizations')
      if (no) return no
      const search = (query.get('search') ?? '').toLowerCase()
      return response(200).json({
        items: mockAdmin.organizations.filter((o) => o.name.toLowerCase().includes(search)),
        nextCursor: null,
      })
    }),

    http.get('/api/v1/admin/organizations/{id}', ({ params, response }) => {
      const instance = `/api/v1/admin/organizations/${params.id}`
      const no = refused(instance)
      if (no) return no
      const organization = mockAdmin.organizations.find((o) => o.id === params.id)
      if (!organization) return problem('not_found', 404, instance)
      return response(200).json({
        organization,
        plan: activeGrant(params.id)?.plan ?? 'free',
        owners: [{ id: mockUser.id, email: mockUser.email, displayName: mockUser.displayName }],
      })
    }),

    http.get('/api/v1/admin/plan-grants', ({ query, response }) => {
      const no = refused('/api/v1/admin/plan-grants')
      if (no) return no
      const id = query.get('subjectId') ?? ''
      return response(200).json({
        enabled: true,
        subscribed: mockAdmin.subscribed.includes(id),
        brandingSubscribed: false,
        items: mockAdmin.planGrants[id] ?? [],
      })
    }),

    http.post('/api/v1/admin/plan-grants', async ({ request, response }) => {
      const no = refused('/api/v1/admin/plan-grants')
      if (no) return no
      const { subjectType, subjectId, endsAt, note, ...body } = await request.json()
      const addOn = body.addOn ?? null
      const id = subjectId ?? ''
      if (!addOn && mockAdmin.subscribed.includes(id))
        return problem('subscription_exists', 409, '/api/v1/admin/plan-grants')
      const previous = activeGrant(id, addOn)
      if (previous) revoke(previous)
      const grant: PlanGrant = {
        id: crypto.randomUUID(),
        plan: addOn ? 'free' : subjectType === 'user' ? 'pro' : 'team',
        addOn,
        maxBrands: body.maxBrands ?? null,
        maxPagesPerBrand: body.maxPagesPerBrand ?? null,
        active: true,
        endsAt: endsAt ?? null,
        note: note ?? null,
        createdAt: new Date().toISOString(),
        revokedAt: null,
      }
      mockAdmin.planGrants[id] = [grant, ...(mockAdmin.planGrants[id] ?? [])]
      return response(200).json(grant)
    }),

    http.delete('/api/v1/admin/plan-grants/{id}', ({ params, response }) => {
      const instance = `/api/v1/admin/plan-grants/${params.id}`
      const no = refused(instance)
      if (no) return no
      const grant = Object.values(mockAdmin.planGrants)
        .flat()
        .find((g) => g.id === params.id)
      if (!grant) return problem('not_found', 404, instance)
      if (grant.active) revoke(grant)
      return response(204).empty()
    }),

    http.get('/api/v1/admin/abuse-reports', ({ query, response }) => {
      const no = refused('/api/v1/admin/abuse-reports')
      if (no) return no
      const resolved = query.get('resolved') === 'true'
      return response(200).json({
        items: mockAdmin.reports.filter((r) => (r.resolvedAt !== null) === resolved),
        nextCursor: null,
      })
    }),

    http.post('/api/v1/admin/abuse-reports/{id}/resolve', async ({ params, request, response }) => {
      const instance = `/api/v1/admin/abuse-reports/${params.id}/resolve`
      const no = refused(instance)
      if (no) return no
      const found = mockAdmin.reports.find((r) => r.id === params.id)
      if (!found) return problem('not_found', 404, instance)
      if (found.resolvedAt) return problem('conflict', 409, instance)
      const { resolution, note } = await request.json()
      const takenDown = resolution === 'taken_down'
      for (const r of takenDown ? openAbout(found) : [found]) {
        Object.assign(r, {
          resolvedAt: new Date().toISOString(),
          resolution,
          note: note ?? null,
          details: null,
          reporterEmail: null,
          linkActive: !takenDown,
        })
      }
      return response(200).json(found)
    }),

    http.get('/api/v1/admin/features', ({ response }) => {
      const no = refused('/api/v1/admin/features')
      if (no) return no
      return response(200).json({ items: mockAdmin.features })
    }),

    http.put('/api/v1/admin/features/{key}', async ({ params, request, response }) => {
      const instance = `/api/v1/admin/features/${params.key}`
      const no = refused(instance)
      if (no) return no
      const found = mockAdmin.features.find((f) => f.key === params.key)
      if (!found) return problem('not_found', 404, instance)
      if (found.locked) return problem('conflict', 409, instance)
      const { enabled } = await request.json()
      Object.assign(found, { enabled: enabled === true, updatedAt: new Date().toISOString() })
      return response(200).json(found)
    }),
  ]
}
