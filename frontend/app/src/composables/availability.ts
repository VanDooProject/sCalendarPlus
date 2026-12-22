import { computed, toValue, type MaybeRefOrGetter } from 'vue'
import { keepPreviousData, useQuery } from '@tanstack/vue-query'
import type { components } from '@scalenderplus/api-client'
import { api } from '@/api'
import { call } from '@/lib/apiError'
import { principalsPerRequest, type AvailabilityPrincipal } from '@/lib/availability'

type Item = components['schemas']['PrincipalAvailabilityResponse']

export interface AvailabilityQuery {
  principals: AvailabilityPrincipal[]
  from: string
  to: string
  timeZone: string
}

/** `POST /availability` of any number of people and groups; paused while there is nobody to ask for. */
export function useAvailability(input: MaybeRefOrGetter<AvailabilityQuery>) {
  return useQuery({
    // Below `['events']`: a changed event changes busy times too.
    queryKey: computed(() => ['events', 'availability', toValue(input)] as const),
    queryFn: async () => {
      const { principals, ...window } = toValue(input)
      const chunks: AvailabilityPrincipal[][] = []
      for (let i = 0; i < principals.length; i += principalsPerRequest) {
        chunks.push(principals.slice(i, i + principalsPerRequest))
      }
      const results = await Promise.all(
        chunks.map((chunk) =>
          call(api.POST('/api/v1/availability', { body: { principals: chunk, ...window } })),
        ),
      )
      return {
        items: results.flatMap((r): Item[] => r.data.items),
        truncated: results.some((r) => r.data.truncated),
      }
    },
    enabled: computed(() => toValue(input).principals.length > 0),
    placeholderData: keepPreviousData,
    staleTime: 0,
  })
}
