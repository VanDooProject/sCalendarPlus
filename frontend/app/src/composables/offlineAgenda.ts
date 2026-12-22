import { computed, watch } from 'vue'
import { useQuery } from '@tanstack/vue-query'
import { api } from '@/api'
import { useCalendarLayers, useSharedWithMe } from '@/composables/calendars'
import { useSession } from '@/composables/session'
import { call } from '@/lib/apiError'
import { fallbackColor } from '@/lib/calendarColors'
import {
  eventsQueryParams,
  toCalendarEvent,
  today,
  visibleEvents,
  type EventsWindow,
  type MappedEvent,
} from '@/lib/calendarView'
import { offlineAllowed, offlineDays, saveOfflineAgenda, toOfflineEvent } from '@/lib/offlineAgenda'

const refreshMs = 15 * 60_000

/**
 * Keeps the stored agenda current while the app is open: on start, after every change of an event
 * (its key is below `['events']`), when the connection or the focus returns, and every 15 minutes.
 * It holds the calendars the user shows, in their colors.
 */
export function useOfflineAgendaSync() {
  const { user } = useSession()
  const { calendars, prefs, layers } = useCalendarLayers()
  const sharedWithMe = useSharedWithMe()
  const timeZone = computed(() => user.value?.timeZone ?? 'UTC')

  const source = computed(() => ({
    timeZone: timeZone.value,
    timeFormat: user.value?.timeFormat,
    calendarIds: layers.value
      .filter((l) => !l.hidden)
      .map((l) => l.calendar.id)
      .sort(),
    sharedWithMe: sharedWithMe.value,
  }))

  const query = useQuery({
    queryKey: computed(() => ['events', 'offline', user.value?.id, source.value] as const),
    queryFn: async () => {
      const { timeZone, timeFormat, calendarIds, sharedWithMe } = source.value
      // The window moves on with the day, so it is not part of the key.
      const from = today(timeZone)
      const to = from.add({ days: offlineDays })
      const instant = (d: typeof from) =>
        d.toZonedDateTime({ timeZone }).toInstant().toString({ smallestUnit: 'second' })
      const window: EventsWindow = {
        from: instant(from),
        to: instant(to),
        timeZone,
        calendarIds,
        sharedWithMe,
      }
      const items =
        calendarIds.length || sharedWithMe
          ? visibleEvents(
              (
                await call(
                  api.GET('/api/v1/events', { params: { query: eventsQueryParams(window) } }),
                )
              ).data.items,
              window,
            )
          : []
      return {
        items,
        timeZone,
        timeFormat,
        from: from.toString(),
        to: to.toString(),
        savedAt: new Date().toISOString(),
      }
    },
    enabled: () =>
      offlineAllowed() && !!user.value && calendars.isSuccess.value && prefs.isSuccess.value,
    staleTime: 60_000,
    refetchInterval: refreshMs,
    refetchOnWindowFocus: true,
  })

  watch(
    [query.data, layers],
    ([data]) => {
      if (!data) return
      const colors = new Map(layers.value.map((l) => [l.calendar.id, l.color]))
      const { items, ...rest } = data
      saveOfflineAgenda({
        version: 1,
        ...rest,
        events: items
          .map((e) => toCalendarEvent(e, (id) => colors.get(id) ?? fallbackColor))
          .filter((e): e is MappedEvent => e !== null)
          .map(toOfflineEvent),
      })
    },
    { immediate: true },
  )
}
