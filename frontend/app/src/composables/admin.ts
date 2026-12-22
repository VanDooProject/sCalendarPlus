import { computed, toValue, type MaybeRefOrGetter } from 'vue'
import { useI18n } from 'vue-i18n'
import { keepPreviousData, useInfiniteQuery, useQuery, useQueryClient } from '@tanstack/vue-query'
import type { components } from '@scalenderplus/api-client'
import { api } from '@/api'
import { useClock } from '@/composables/timeFormat'
import { ApiError, call } from '@/lib/apiError'

export type AdminUser = components['schemas']['AdminUserResponse']
export type AdminOrganization = components['schemas']['AdminOrganizationResponse']
export type PlanGrant = components['schemas']['AdminPlanGrantResponse']
export type AbuseReport = components['schemas']['AbuseReportResponse']
export type FeatureFlag = components['schemas']['FeatureFlagResponse']

export const abuseReasons = ['spam', 'phishing', 'illegal', 'other'] as const
export type AbuseReason = (typeof abuseReasons)[number]

export const adminKeys = {
  all: ['admin'] as const,
  overview: ['admin', 'overview'] as const,
  users: ['admin', 'users'] as const,
  organizations: ['admin', 'organizations'] as const,
  planGrants: ['admin', 'plan-grants'] as const,
  reports: ['admin', 'reports'] as const,
  features: ['admin', 'features'] as const,
}

const pageSize = 50
const retry = (count: number, error: unknown) => !(error instanceof ApiError) && count < 2
const firstPage = undefined as string | undefined

/** Numbers of the instance; also tells whether the console is open for the user (404, `two_factor_required`). */
export function useAdminOverview() {
  return useQuery({
    queryKey: adminKeys.overview,
    queryFn: async () => (await call(api.GET('/api/v1/admin/overview'))).data,
    retry,
  })
}

/** Accounts, newest first. */
export function useAdminUsers(
  search: MaybeRefOrGetter<string>,
  suspended: MaybeRefOrGetter<boolean>,
) {
  const query = useInfiniteQuery({
    queryKey: computed(() => [...adminKeys.users, toValue(search), toValue(suspended)]),
    queryFn: async ({ pageParam }) =>
      (
        await call(
          api.GET('/api/v1/admin/users', {
            params: {
              query: {
                search: toValue(search) || undefined,
                suspended: toValue(suspended) || undefined,
                limit: pageSize,
                cursor: pageParam,
              },
            },
          }),
        )
      ).data,
    initialPageParam: firstPage,
    // Keep the list in place while typing.
    placeholderData: keepPreviousData,
    getNextPageParam: (page) => page.nextCursor ?? undefined,
    retry,
  })
  return { query, items: computed(() => query.data.value?.pages.flatMap((p) => p.items) ?? []) }
}

export function useAdminUser(id: MaybeRefOrGetter<string>) {
  return useQuery({
    queryKey: computed(() => [...adminKeys.users, 'details', toValue(id)]),
    queryFn: async () =>
      (await call(api.GET('/api/v1/admin/users/{id}', { params: { path: { id: toValue(id) } } })))
        .data,
    retry,
  })
}

/** Organizations, newest first. */
export function useAdminOrganizations(search: MaybeRefOrGetter<string>) {
  const query = useInfiniteQuery({
    queryKey: computed(() => [...adminKeys.organizations, toValue(search)]),
    queryFn: async ({ pageParam }) =>
      (
        await call(
          api.GET('/api/v1/admin/organizations', {
            params: {
              query: { search: toValue(search) || undefined, limit: pageSize, cursor: pageParam },
            },
          }),
        )
      ).data,
    initialPageParam: firstPage,
    placeholderData: keepPreviousData,
    getNextPageParam: (page) => page.nextCursor ?? undefined,
    retry,
  })
  return { query, items: computed(() => query.data.value?.pages.flatMap((p) => p.items) ?? []) }
}

export function useAdminOrganization(id: MaybeRefOrGetter<string>) {
  return useQuery({
    queryKey: computed(() => [...adminKeys.organizations, 'details', toValue(id)]),
    queryFn: async () =>
      (
        await call(
          api.GET('/api/v1/admin/organizations/{id}', { params: { path: { id: toValue(id) } } }),
        )
      ).data,
    retry,
  })
}

/** Who can be given a paid plan: a user gets Pro, an organization Team. */
export interface PlanGrantSubject {
  type: 'user' | 'organization'
  id: string
}

export function usePlanGrants(subject: MaybeRefOrGetter<PlanGrantSubject>) {
  return useQuery({
    queryKey: computed(() => [...adminKeys.planGrants, toValue(subject).type, toValue(subject).id]),
    queryFn: async () => {
      const { type, id } = toValue(subject)
      return (
        await call(
          api.GET('/api/v1/admin/plan-grants', {
            params: { query: { subjectType: type, subjectId: id } },
          }),
        )
      ).data
    },
    retry,
  })
}

/** Open reports, oldest first, or resolved ones, newest first. */
export function useAbuseReports(resolved: MaybeRefOrGetter<boolean>) {
  const query = useInfiniteQuery({
    queryKey: computed(() => [...adminKeys.reports, toValue(resolved)]),
    queryFn: async ({ pageParam }) =>
      (
        await call(
          api.GET('/api/v1/admin/abuse-reports', {
            params: {
              query: { resolved: toValue(resolved), limit: pageSize, cursor: pageParam },
            },
          }),
        )
      ).data,
    initialPageParam: firstPage,
    getNextPageParam: (page) => page.nextCursor ?? undefined,
    retry,
  })
  return { query, items: computed(() => query.data.value?.pages.flatMap((p) => p.items) ?? []) }
}

export function useFeatureFlags() {
  return useQuery({
    queryKey: adminKeys.features,
    queryFn: async () => (await call(api.GET('/api/v1/admin/features'))).data.items,
    retry,
  })
}

/** Admin API calls; each refreshes everything the console shows. */
export function useAdminActions() {
  const queryClient = useQueryClient()
  const refresh = () => queryClient.invalidateQueries({ queryKey: adminKeys.all })

  async function suspend(id: string, reason: string) {
    await call(
      api.POST('/api/v1/admin/users/{id}/suspend', { params: { path: { id } }, body: { reason } }),
    )
    await refresh()
  }

  async function unsuspend(id: string) {
    await call(api.POST('/api/v1/admin/users/{id}/unsuspend', { params: { path: { id } } }))
    await refresh()
  }

  async function resolve(id: string, resolution: 'dismissed' | 'taken_down', note: string) {
    await call(
      api.POST('/api/v1/admin/abuse-reports/{id}/resolve', {
        params: { path: { id } },
        body: { resolution, note: note || null },
      }),
    )
    await refresh()
  }

  async function setFeature(key: string, enabled: boolean) {
    await call(
      api.PUT('/api/v1/admin/features/{key}', { params: { path: { key } }, body: { enabled } }),
    )
    await refresh()
  }

  /** `endsAt`: null = until it is taken back. `branding`: gives own branding, null = the plan. */
  async function grantPlan(
    subject: PlanGrantSubject,
    endsAt: string | null,
    note: string,
    branding: { maxBrands: number | null; maxPagesPerBrand: number | null } | null = null,
  ) {
    await call(
      api.POST('/api/v1/admin/plan-grants', {
        body: {
          subjectType: subject.type,
          subjectId: subject.id,
          endsAt,
          note: note || null,
          ...(branding && { addOn: 'branding', ...branding }),
        },
      }),
    )
    await refresh()
  }

  async function revokePlanGrant(id: string) {
    await call(api.DELETE('/api/v1/admin/plan-grants/{id}', { params: { path: { id } } }))
    await refresh()
  }

  return { suspend, unsuspend, resolve, setFeature, grantPlan, revokePlanGrant }
}

export function useDateTime() {
  const { locale } = useI18n()
  const clock = useClock()
  const format = computed(
    () =>
      new Intl.DateTimeFormat(locale.value, {
        dateStyle: 'medium',
        timeStyle: 'short',
        ...clock.value,
      }),
  )
  return (value: string) => format.value.format(new Date(value))
}
