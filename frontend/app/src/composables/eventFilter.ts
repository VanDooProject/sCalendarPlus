import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useMutation, useQuery, useQueryClient } from '@tanstack/vue-query'
import type { EventFilterResponse } from '@scalenderplus/api-client'
import { useToast } from '@scalenderplus/ui'
import { api } from '@/api'
import { call } from '@/lib/apiError'
import { errorMessage, isApiError } from '@/lib/errorMessages'

export const eventFilterQueryKey = ['event-filter'] as const
/** Below `['events']`: any event change can add or remove a category. */
export const eventCategoriesQueryKey = ['events', 'categories'] as const

/** `GET /events/categories`: the categories of the events the user may read. */
export function useEventCategories() {
  return useQuery({
    queryKey: eventCategoriesQueryKey,
    queryFn: async () => (await call(api.GET('/api/v1/events/categories'))).data.items,
    staleTime: 60_000,
  })
}

/**
 * The personal category filter (`GET/PUT /me/event-filter`), stored in the account. A change shows at
 * once and is rolled back when saving fails; after a `412` (another tab) the stored one is loaded.
 */
export function useEventFilter() {
  const queryClient = useQueryClient()
  const toast = useToast()
  const { t } = useI18n()
  const filter = useQuery({
    queryKey: eventFilterQueryKey,
    queryFn: async () => (await call(api.GET('/api/v1/me/event-filter'))).data,
    staleTime: 60_000,
  })
  const current = () => queryClient.getQueryData<EventFilterResponse>(eventFilterQueryKey)

  const update = useMutation({
    // One at a time: each change needs the etag of the one before.
    scope: { id: 'event-filter' },
    mutationFn: async (categories: string[]) =>
      (
        await call(
          api.PUT('/api/v1/me/event-filter', {
            params: { header: { 'If-Match': current()?.etag ?? '*' } },
            body: { categories },
          }),
        )
      ).data,
    onMutate: async (categories) => {
      await queryClient.cancelQueries({ queryKey: eventFilterQueryKey })
      const previous = current()
      queryClient.setQueryData<EventFilterResponse>(eventFilterQueryKey, {
        categories,
        etag: previous?.etag ?? '*',
      })
      return { previous }
    },
    onSuccess: (data) => {
      // A newer change may be waiting: keep what it shows, take the etag.
      queryClient.setQueryData<EventFilterResponse>(eventFilterQueryKey, (old) => ({
        categories: old?.categories ?? data.categories,
        etag: data.etag,
      }))
    },
    onError: (error, _categories, context) => {
      queryClient.setQueryData(eventFilterQueryKey, context?.previous)
      void queryClient.invalidateQueries({ queryKey: eventFilterQueryKey })
      const changed = isApiError(error, 'precondition_failed')
      toast.show({
        variant: 'error',
        title: changed ? t('categories.changed') : errorMessage(t, error),
      })
    },
  })

  const categories = computed(() => filter.data.value?.categories ?? [])
  return { filter, categories, setCategories: (next: string[]) => update.mutate(next) }
}
