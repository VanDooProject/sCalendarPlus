import { computed, onScopeDispose, ref, toValue, watch, type MaybeRefOrGetter } from 'vue'
import { useQuery } from '@tanstack/vue-query'
import { api } from '@/api'
import { useCalendars } from '@/composables/calendars'
import { useSession } from '@/composables/session'
import { call } from '@/lib/apiError'
import { conflictCalendarIds, conflictingEvents, formWindow } from '@/lib/eventConflicts'
import type { EventFormValues } from '@/lib/eventForm'

/** Wait for the user to finish typing a date or time. */
const debounceMs = 300

/**
 * Events that overlap the time in the event dialog. Only a hint: a failed request shows nothing and
 * never keeps anybody from saving. Of a series only the date in the form is checked.
 */
export function useEventConflicts(input: {
  active: MaybeRefOrGetter<boolean>
  values: MaybeRefOrGetter<EventFormValues>
  eventId: MaybeRefOrGetter<string | undefined>
  timeZone: MaybeRefOrGetter<string>
}) {
  const { user } = useSession()
  const calendars = useCalendars()

  const wanted = computed(() => {
    if (!toValue(input.active) || !calendars.data.value) return null
    const values = toValue(input.values)
    const window = formWindow(values, toValue(input.timeZone))
    if (!window) return null
    return {
      ...window,
      timeZone: toValue(input.timeZone),
      calendarIds: conflictCalendarIds(calendars.data.value, user.value?.id, values.calendarId),
    }
  })
  const key = computed(() => JSON.stringify(wanted.value))

  const query = ref(wanted.value)
  let timer: ReturnType<typeof setTimeout> | undefined
  watch(key, () => {
    clearTimeout(timer)
    // An outdated hint is worse than none.
    query.value = null
    timer = setTimeout(() => (query.value = wanted.value), debounceMs)
  })
  onScopeDispose(() => clearTimeout(timer))

  const events = useQuery({
    queryKey: computed(() => ['events', 'conflicts', query.value] as const),
    queryFn: async () =>
      (
        await call(
          api.GET('/api/v1/events', {
            params: { query: { ...query.value!, expand: 'occurrences' } },
          }),
        )
      ).data.items,
    enabled: computed(() => !!query.value && query.value.calendarIds.length > 0),
    staleTime: 0,
  })

  return computed(() =>
    query.value ? conflictingEvents(events.data.value ?? [], toValue(input.eventId)) : [],
  )
}
