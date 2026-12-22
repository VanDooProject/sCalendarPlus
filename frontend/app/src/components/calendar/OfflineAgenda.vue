<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { CloudOff, MapPin } from '@lucide/vue'
import { UiButton } from '@scalendarplus/ui'
import { offlineAgendaDays, type OfflineAgenda, type OfflineEvent } from '@/lib/offlineAgenda'
import { clockOptions } from '@/lib/timeFormat'

/** The agenda stored on this device (read-only), shown while the server can't be reached. */
const props = defineProps<{
  agenda: OfflineAgenda
  retrying?: boolean
  /** The page has no other heading (the app was opened offline). */
  headingLevel?: 'h1' | 'h2'
}>()
defineEmits<{ retry: [] }>()

const { t, locale } = useI18n()
/** From the stored agenda: opened offline, there is no profile to ask. */
const clock = computed(() => clockOptions(props.agenda.timeFormat))

const days = computed(() => offlineAgendaDays(props.agenda).filter((d) => d.events.length > 0))
const savedAt = computed(() =>
  new Intl.DateTimeFormat(locale.value, {
    dateStyle: 'medium',
    timeStyle: 'short',
    timeZone: props.agenda.timeZone,
    ...clock.value,
  }).format(new Date(props.agenda.savedAt)),
)
const dayTitle = (date: string) =>
  new Intl.DateTimeFormat(locale.value, {
    weekday: 'long',
    day: 'numeric',
    month: 'long',
    timeZone: 'UTC',
  }).format(new Date(`${date}T00:00:00Z`))

/** The part of the event on that day: a night shift reads "22:00 –" and "– 06:00". */
function timeOf(event: OfflineEvent, date: string): string {
  if (event.allDay) return t('calendar.allDay')
  const zone = props.agenda.timeZone
  const dateIn = (value: string) =>
    new Intl.DateTimeFormat('en-CA', { timeZone: zone }).format(new Date(value))
  const time = new Intl.DateTimeFormat(locale.value, {
    hour: 'numeric',
    minute: '2-digit',
    timeZone: zone,
    ...clock.value,
  })
  const start = new Date(event.start)
  const end = new Date(event.end)
  const startsHere = dateIn(event.start) === date
  const endsHere = dateIn(event.end) === date
  if (startsHere && endsHere) return time.formatRange(start, end)
  if (startsHere) return `${time.format(start)} –`
  if (endsHere) return `– ${time.format(end)}`
  return t('calendar.allDay')
}
const titleOf = (event: OfflineEvent) =>
  event.title || (event.busy ? t('calendar.busy') : t('offline.untitled'))
</script>

<template>
  <section class="mx-auto flex w-full max-w-2xl flex-col gap-5" data-testid="offline-agenda">
    <div
      class="flex flex-col gap-3 rounded-2xl border border-border bg-surface-raised p-4 sm:flex-row sm:items-center"
      role="status"
    >
      <CloudOff class="size-5 shrink-0 text-on-surface-muted" aria-hidden="true" />
      <div class="flex-1 text-sm">
        <component :is="headingLevel ?? 'h2'" class="font-semibold">
          {{ t('offline.title') }}
        </component>
        <p class="text-on-surface-muted">{{ t('offline.text', { time: savedAt }) }}</p>
      </div>
      <UiButton
        variant="secondary"
        size="sm"
        :loading="retrying"
        data-testid="offline-retry"
        @click="$emit('retry')"
      >
        {{ t('common.retry') }}
      </UiButton>
    </div>

    <p v-if="days.length === 0" class="text-sm text-on-surface-muted">{{ t('offline.empty') }}</p>
    <section v-for="day in days" :key="day.date" class="flex flex-col gap-2">
      <component
        :is="headingLevel === 'h1' ? 'h2' : 'h3'"
        class="text-sm font-semibold text-on-surface-muted"
      >
        {{ dayTitle(day.date) }}
      </component>
      <ul class="divide-y divide-border rounded-2xl border border-border bg-surface-raised">
        <li
          v-for="event in day.events"
          :key="event.id"
          class="flex items-start gap-3 px-4 py-3 text-sm"
          data-testid="offline-event"
        >
          <span
            class="mt-1 size-2.5 shrink-0 rounded-full"
            :style="{ backgroundColor: event.color }"
            aria-hidden="true"
          />
          <span class="w-28 shrink-0 text-on-surface-muted tabular-nums">
            {{ timeOf(event, day.date) }}
          </span>
          <span class="min-w-0 flex-1">
            <span class="font-medium break-words">{{ titleOf(event) }}</span>
            <span
              v-if="event.location"
              class="flex items-center gap-1 break-words text-on-surface-muted"
            >
              <MapPin class="size-3.5 shrink-0" aria-hidden="true" />{{ event.location }}
            </span>
          </span>
        </li>
      </ul>
    </section>
  </section>
</template>
