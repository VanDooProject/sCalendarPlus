import { computed, shallowRef, type Ref } from 'vue'
import { keepPreviousData, useQuery } from '@tanstack/vue-query'
import type { EventResponse } from '@scalenderplus/api-client'
import { api } from '@/api'
import { call } from '@/lib/apiError'

/** Shortest query the api accepts. */
export const minSearchLength = 2

/** `GET /events/search` for `text` (nothing is sent below {@link minSearchLength}). */
export function useEventSearch(text: Ref<string>) {
  const query = computed(() => text.value.trim())
  return useQuery({
    queryKey: computed(() => ['events', 'search', query.value]),
    queryFn: async ({ signal }) =>
      (
        await call(
          api.GET('/api/v1/events/search', { params: { query: { q: query.value } }, signal }),
        )
      ).data,
    enabled: computed(() => query.value.length >= minSearchLength),
    placeholderData: keepPreviousData,
  })
}

/** The search result to show on the calendar page (it clears it when the details open). */
const openedResult = shallowRef<EventResponse | null>(null)

export function useOpenedResult() {
  return openedResult
}
