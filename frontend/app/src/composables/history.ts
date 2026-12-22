import { computed, toValue, type MaybeRefOrGetter } from 'vue'
import { useInfiniteQuery } from '@tanstack/vue-query'
import { api } from '@/api'
import { call } from '@/lib/apiError'

export type HistoryResource = 'calendar' | 'event' | 'group'

export const historyKeys = {
  of: (type: HistoryResource, id: string) => ['history', type, id] as const,
}

const pageSize = 20

/**
 * `GET /audit`: who changed what in a calendar (with its events), event or group, newest first.
 * Only for those who manage it. Reloaded whenever the view opens: every change adds an entry.
 */
export function useHistory(type: HistoryResource, id: MaybeRefOrGetter<string>) {
  const query = useInfiniteQuery({
    queryKey: computed(() => historyKeys.of(type, toValue(id))),
    queryFn: async ({ pageParam }) =>
      (
        await call(
          api.GET('/api/v1/audit', {
            params: {
              query: {
                resourceType: type,
                resourceId: toValue(id),
                limit: pageSize,
                ...(pageParam ? { cursor: pageParam } : {}),
              },
            },
          }),
        )
      ).data,
    initialPageParam: null as string | null,
    getNextPageParam: (last) => last.nextCursor ?? null,
    staleTime: 0,
    retry: false,
  })
  const pages = computed(() => query.data.value?.pages ?? [])
  return {
    query,
    entries: computed(() => pages.value.flatMap((p) => p.items)),
    names: computed<Record<string, string>>(() =>
      Object.assign({}, ...pages.value.map((p) => p.names)),
    ),
    /** Plan and limit of the owner; null while loading. */
    plan: computed(() => pages.value[0] ?? null),
  }
}
