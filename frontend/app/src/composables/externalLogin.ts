import { computed } from 'vue'
import { useQuery } from '@tanstack/vue-query'
import { api } from '@/api'
import { call } from '@/lib/apiError'

/** Names of the login providers the app knows; brand names, not translated. */
const providerNames: Record<string, string> = { google: 'Google', microsoft: 'Microsoft' }

export const providerName = (provider: string): string => providerNames[provider] ?? provider

/** Address to send the browser to (a navigation, not an API call); it returns to `/login/external`. */
export function externalLoginUrl(
  provider: string,
  options: { next?: string; remember?: boolean; link?: boolean } = {},
): string {
  const query = new URLSearchParams()
  if (options.next) query.set('next', options.next)
  if (options.remember) query.set('remember', 'true')
  if (options.link) query.set('link', 'true')
  const search = query.toString()
  return `/api/v1/auth/external/${encodeURIComponent(provider)}${search ? `?${search}` : ''}`
}

/** Google and Microsoft, when configured on this instance; empty until known (and if asking fails). */
export function useExternalProviders() {
  const query = useQuery({
    queryKey: ['external-providers'],
    queryFn: async () => (await call(api.GET('/api/v1/auth/external/providers'))).data.providers,
    staleTime: Infinity,
    meta: { handlesErrors: true },
  })
  return computed(() => query.data.value ?? [])
}
