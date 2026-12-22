import { computed, ref, toValue, watch, type MaybeRefOrGetter } from 'vue'
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import type { components } from '@scalenderplus/api-client'
import { api } from '@/api'
import { ApiError, call } from '@/lib/apiError'

/** A subscription to an external calendar (never its address, only the host; api.md "ICS subscriptions"). */
export type IcsSubscription = components['schemas']['IcsSubscriptionResponse']

export const subscriptionsKey = (calendarId: string) =>
  ['calendars', calendarId, 'ics-subscriptions'] as const

/** Update intervals offered, in minutes; the plan's minimum hides shorter ones. */
export const subscriptionIntervals = [15, 60, 360, 1440, 10080] as const

/** Codes of `lastError` and of `ics_fetch_failed` that have a message (`icsSubscriptions.reasons.*`). */
const reasons = [
  'unreachable',
  'timeout',
  'blocked_address',
  'redirect',
  'access_denied',
  'not_found',
  'http_error',
  'too_large',
  'not_ics',
  'too_many_events',
  'too_complex',
  'calendar_frozen',
  'creator_lost_access',
] as const

export function subscriptionReasonKey(code: unknown): string {
  const known = reasons.find((r) => r === code) ?? 'unknown'
  return `icsSubscriptions.reasons.${known}`
}

/** While an update runs in the background the list is asked again this often … */
const pollMs = 2_000
/** … but not forever: the worker may be busy or down. */
const pollForMs = 60_000

/**
 * `GET /calendars/{id}/ics-subscriptions` (calendar `manage`). After {@link expectUpdate} the list polls until an
 * update finished, and then reloads the events.
 */
export function useSubscriptions(calendarId: MaybeRefOrGetter<string>) {
  const queryClient = useQueryClient()
  const pollUntil = ref(0)
  const query = useQuery({
    queryKey: computed(() => subscriptionsKey(toValue(calendarId))),
    queryFn: async () =>
      (
        await call(
          api.GET('/api/v1/calendars/{id}/ics-subscriptions', {
            params: { path: { id: toValue(calendarId) } },
          }),
        )
      ).data,
    retry: (count, error) => !(error instanceof ApiError) && count < 2,
    refetchInterval: () => (Date.now() < pollUntil.value ? pollMs : false),
  })

  const runs = computed(() => query.data.value?.items.map((s) => `${s.id} ${s.lastRunAt}`))
  watch(runs, (now, before) => {
    if (!now || !before || !now.some((r) => !r.endsWith(' null') && !before.includes(r))) return
    pollUntil.value = 0
    void queryClient.invalidateQueries({ queryKey: ['events'] })
  })

  const refresh = () =>
    queryClient.invalidateQueries({ queryKey: subscriptionsKey(toValue(calendarId)) })

  /** An update was queued: watch for its result. */
  function expectUpdate() {
    pollUntil.value = Date.now() + pollForMs
    return refresh()
  }

  return { query, refresh, expectUpdate }
}
