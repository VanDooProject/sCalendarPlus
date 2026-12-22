import { useQuery, useQueryClient } from '@tanstack/vue-query'
import type { components } from '@scalendarplus/api-client'
import { api } from '@/api'
import { ApiError, call } from '@/lib/apiError'

/** An app password for a CalDAV calendar app (never the secret). */
export type AppPassword = components['schemas']['AppPasswordResponse']
/** An app password with its secret, returned only on create. */
export type IssuedAppPassword = components['schemas']['IssuedAppPasswordResponse']

export const appPasswordsKey = ['app-passwords'] as const

/** `GET /app-passwords`: the user's active app passwords and the CalDAV server address. */
export function useAppPasswords() {
  return useQuery({
    queryKey: appPasswordsKey,
    queryFn: async () => (await call(api.GET('/api/v1/app-passwords'))).data,
    retry: (count, error) => !(error instanceof ApiError) && count < 2,
  })
}

/** App password API calls that keep the cached list current. */
export function useAppPasswordActions() {
  const queryClient = useQueryClient()
  const refresh = () => queryClient.invalidateQueries({ queryKey: appPasswordsKey })

  async function create(name: string) {
    const { data } = await call(api.POST('/api/v1/app-passwords', { body: { name } }))
    await refresh()
    return data
  }

  async function revoke(id: string) {
    try {
      await call(api.DELETE('/api/v1/app-passwords/{id}', { params: { path: { id } } }))
    } catch (error) {
      // Already gone (another tab): the goal is reached.
      if (!(error instanceof ApiError && error.status === 404)) throw error
    }
    await refresh()
  }

  return { create, revoke }
}
