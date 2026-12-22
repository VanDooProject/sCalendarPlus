import { computed, ref, watch } from 'vue'
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import type { components } from '@scalendarplus/api-client'
import { api } from '@/api'
import { ApiError, call } from '@/lib/apiError'

/** An account on an external CalDAV server, with the calendars linked from it (never its password). */
export type CalDavAccount = components['schemas']['CalDavConnectionResponse']
export type CalDavLink = components['schemas']['CalDavLinkResponse']
export type RemoteCalendar = components['schemas']['RemoteCalendarResponse']

export const caldavAccountsKey = ['caldav-connections'] as const

/**
 * Providers with a known server address. Zoho has one per region; Google and Outlook are missing because they do not
 * offer CalDAV with a password.
 */
export const caldavProviders = [
  { value: 'zoho', url: 'https://calendar.zoho.com/' },
  { value: 'icloud', url: 'https://caldav.icloud.com/' },
  { value: 'fastmail', url: 'https://caldav.fastmail.com/' },
  { value: 'other', url: '' },
] as const
export type CalDavProvider = (typeof caldavProviders)[number]['value']

/** Codes of `lastError` and of `caldav_failed` that have a message (`caldavAccounts.reasons.*`). */
const reasons = [
  'unreachable',
  'timeout',
  'blocked_address',
  'redirect',
  'access_denied',
  'forbidden',
  'http_error',
  'too_large',
  'not_caldav',
  'calendar_gone',
  'calendar_frozen',
  'lost_access',
  'plan_read_only',
  'many_deletions',
] as const

export function caldavReasonKey(code: unknown): string {
  return `caldavAccounts.reasons.${reasons.find((r) => r === code) ?? 'unknown'}`
}

/** While a sync runs in the background the list is asked again this often, for at most a minute. */
const pollMs = 2_000
const pollForMs = 60_000

/**
 * `GET /caldav-connections`. After {@link useCalDavAccounts.expectSync} the list polls until a sync finished, and then
 * reloads the events.
 */
export function useCalDavAccounts() {
  const queryClient = useQueryClient()
  const pollUntil = ref(0)
  const query = useQuery({
    queryKey: caldavAccountsKey,
    queryFn: async () => (await call(api.GET('/api/v1/caldav-connections'))).data.items,
    retry: (count, error) => !(error instanceof ApiError) && count < 2,
    refetchInterval: () => (Date.now() < pollUntil.value ? pollMs : false),
  })

  const runs = computed(() =>
    query.data.value?.flatMap((a) => a.links.map((l) => `${l.id} ${l.lastRunAt}`)),
  )
  watch(runs, (now, before) => {
    if (!now || !before || !now.some((r) => !r.endsWith(' null') && !before.includes(r))) return
    pollUntil.value = 0
    void queryClient.invalidateQueries({ queryKey: ['events'] })
  })

  const refresh = () => queryClient.invalidateQueries({ queryKey: caldavAccountsKey })
  function expectSync() {
    pollUntil.value = Date.now() + pollForMs
    return refresh()
  }

  return { query, refresh, expectSync }
}
