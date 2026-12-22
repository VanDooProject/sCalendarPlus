import { computed, toValue, type MaybeRefOrGetter } from 'vue'
import {
  queryOptions,
  useMutation,
  useQuery,
  useQueryClient,
  type QueryClient,
} from '@tanstack/vue-query'
import type { components } from '@scalendarplus/api-client'
import { api } from '@/api'
import { ApiError, call } from '@/lib/apiError'
import { leaveTo } from '@/lib/leave'
import type { BillingInterval } from '@/lib/prices'
import { activeSubscription } from './billing'
import { entitlementsQueryKey } from './entitlements'
import { groupKeys } from './groups'
import { useSession } from './session'

export type Organization = components['schemas']['OrganizationResponse']
export type OrganizationMember = components['schemas']['OrganizationMemberResponse']
export type OrganizationGroup = components['schemas']['OrganizationGroupResponse']

/** Query keys of organizations; everything of one is below its id. */
export const organizationKeys = {
  all: ['organizations'] as const,
  list: (userId: string | null) => ['organizations', 'list', userId] as const,
  detail: (id: string) => ['organizations', id] as const,
  members: (id: string) => ['organizations', id, 'members'] as const,
  groups: (id: string) => ['organizations', id, 'groups'] as const,
  usage: (id: string) => ['organizations', id, 'usage'] as const,
  billing: (id: string) => ['organizations', id, 'billing'] as const,
}

const retry = (count: number, error: Error) => !(error instanceof ApiError) && count < 2

/** My organizations and whether this instance lets me create one. */
export function useOrganizations() {
  const { user } = useSession()
  const userId = computed(() => user.value?.id ?? null)
  return useQuery({
    queryKey: computed(() => organizationKeys.list(userId.value)),
    queryFn: async () => (await call(api.GET('/api/v1/orgs'))).data,
    enabled: computed(() => userId.value !== null),
  })
}

export function organizationQuery(id: string) {
  return queryOptions({
    queryKey: organizationKeys.detail(id),
    queryFn: async () => {
      const { data, response } = await call(
        api.GET('/api/v1/orgs/{id}', { params: { path: { id } } }),
      )
      return { organization: data, etag: response.headers.get('ETag') }
    },
    retry,
  })
}

export function useOrganization(id: MaybeRefOrGetter<string>) {
  return useQuery(computed(() => organizationQuery(toValue(id))))
}

export function useOrganizationMembers(id: MaybeRefOrGetter<string>) {
  return useQuery(
    computed(() => ({
      queryKey: organizationKeys.members(toValue(id)),
      queryFn: async () =>
        (await call(api.GET('/api/v1/orgs/{id}/members', path(toValue(id))))).data.items,
      retry,
      staleTime: 0,
    })),
  )
}

/** The groups it pays for (admins and owners). */
export function useOrganizationGroups(id: MaybeRefOrGetter<string>) {
  return useQuery(
    computed(() => ({
      queryKey: organizationKeys.groups(toValue(id)),
      queryFn: async () =>
        (await call(api.GET('/api/v1/orgs/{id}/groups', path(toValue(id))))).data.items,
      retry,
      staleTime: 0,
    })),
  )
}

/** Its plan, limits and usage (admins and owners). */
export function useOrganizationUsage(
  id: MaybeRefOrGetter<string>,
  enabled: MaybeRefOrGetter<boolean>,
) {
  return useQuery(
    computed(() => ({
      queryKey: organizationKeys.usage(toValue(id)),
      queryFn: async () =>
        (await call(api.GET('/api/v1/orgs/{id}/entitlements', path(toValue(id))))).data,
      retry,
      staleTime: 0,
      enabled: toValue(enabled),
    })),
  )
}

/** Its subscription (owners, on instances with billing). */
export function useOrganizationBilling(
  id: MaybeRefOrGetter<string>,
  enabled: MaybeRefOrGetter<boolean>,
) {
  const query = useQuery(
    computed(() => ({
      queryKey: organizationKeys.billing(toValue(id)),
      queryFn: async () =>
        (await call(api.GET('/api/v1/orgs/{id}/subscription', path(toValue(id))))).data,
      retry,
      refetchOnWindowFocus: true,
      enabled: toValue(enabled),
    })),
  )
  const billing = computed(() => query.data.value ?? null)
  return { query, billing, active: computed(() => activeSubscription(billing.value)) }
}

/** Opens the provider's checkout page for Team. */
export function useOrganizationCheckout(id: MaybeRefOrGetter<string>) {
  return useMutation({
    mutationFn: async (interval: BillingInterval) =>
      (
        await call(
          api.POST('/api/v1/orgs/{id}/checkout-session', {
            ...path(toValue(id)),
            body: { interval },
          }),
        )
      ).data,
    onSuccess: ({ url }) => leaveTo(url),
  })
}

export function useOrganizationPortal(id: MaybeRefOrGetter<string>) {
  return useMutation({
    mutationFn: async () =>
      (await call(api.POST('/api/v1/orgs/{id}/portal-session', path(toValue(id))))).data,
    onSuccess: ({ url }) => leaveTo(url),
  })
}

/** After a change of an organization: reload it, the list, and what its plan governs. */
export async function refreshOrganizations(queryClient: QueryClient) {
  await Promise.all([
    queryClient.invalidateQueries({ queryKey: organizationKeys.all }),
    queryClient.invalidateQueries({ queryKey: groupKeys.all }),
    queryClient.invalidateQueries({ queryKey: entitlementsQueryKey }),
    queryClient.invalidateQueries({ queryKey: ['calendars'] }),
  ])
}

/** Runs a change and reloads; also after a failure, since that often means the page is outdated. */
export function useOrganizationChange() {
  const queryClient = useQueryClient()
  return async function run<T>(change: () => Promise<T>): Promise<T> {
    try {
      return await change()
    } finally {
      await refreshOrganizations(queryClient)
    }
  }
}

function path(id: string) {
  return { params: { path: { id } } }
}
