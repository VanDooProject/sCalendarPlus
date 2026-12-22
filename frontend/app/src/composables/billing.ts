import { computed, toValue, type MaybeRefOrGetter } from 'vue'
import { useMutation, useQuery } from '@tanstack/vue-query'
import type { components } from '@scalendarplus/api-client'
import { api } from '@/api'
import { call } from '@/lib/apiError'
import { leaveTo } from '@/lib/leave'
import type { BillingInterval } from '@/lib/prices'
import { useEntitlements } from './entitlements'
import { useSession } from './session'

export type Billing = components['schemas']['BillingResponse']

/** Prefix of the billing queries; one per user. */
export const billingQueryKey = ['billing'] as const

/** Subscription states that grant the plan (a failed payment keeps it while it is retried). */
const entitledStatuses = ['trialing', 'active', 'past_due']

/** The subscription while it grants a plan; an ended one is null. */
export function activeSubscription(billing: Billing | null) {
  const subscription = billing?.subscription
  return subscription && entitledStatuses.includes(subscription.status) ? subscription : null
}

/**
 * `GET /billing/subscription` of the signed-in user. Not asked on instances without billing
 * (plan `selfhost`), where the route answers 404.
 */
export function useBilling(enabled: MaybeRefOrGetter<boolean> = true) {
  const { user } = useSession()
  const { entitlements } = useEntitlements()
  const userId = computed(() => user.value?.id ?? null)
  const hasBilling = computed(
    () => entitlements.value !== null && entitlements.value.plan !== 'selfhost',
  )
  const query = useQuery({
    queryKey: [...billingQueryKey, userId],
    queryFn: async () => (await call(api.GET('/api/v1/billing/subscription'))).data,
    enabled: computed(() => userId.value !== null && hasBilling.value && toValue(enabled)),
    refetchOnWindowFocus: true,
  })
  const billing = computed(() => (hasBilling.value ? (query.data.value ?? null) : null))
  const active = computed(() => activeSubscription(billing.value))
  return { query, billing, active }
}

/** Opens the provider's checkout page for Pro. */
export function useCheckout() {
  return useMutation({
    mutationFn: async (interval: BillingInterval) =>
      (await call(api.POST('/api/v1/billing/checkout-session', { body: { interval } }))).data,
    onSuccess: ({ url }) => leaveTo(url),
  })
}

/** Opens the provider's portal (payment method, invoices, cancellation). */
export function useBillingPortal() {
  return useMutation({
    mutationFn: async () => (await call(api.POST('/api/v1/billing/portal-session'))).data,
    onSuccess: ({ url }) => leaveTo(url),
  })
}
