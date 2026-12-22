<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { CalendarClock, MapPin, User } from '@lucide/vue'
import { useClock } from '@/composables/timeFormat'

/** When, where and for whom, in the guest's time zone. */
const props = defineProps<{
  start: string
  end: string
  timeZone: string
  location?: string | null
  name?: string
}>()
const { locale } = useI18n()
const clock = useClock()

const when = computed(() =>
  new Intl.DateTimeFormat(locale.value, {
    weekday: 'long',
    day: 'numeric',
    month: 'long',
    year: 'numeric',
    hour: 'numeric',
    minute: '2-digit',
    timeZone: props.timeZone,
    ...clock.value,
  }).formatRange(new Date(props.start), new Date(props.end)),
)
</script>

<template>
  <ul class="flex flex-col gap-2 rounded-xl bg-surface-muted p-4 text-sm">
    <li class="flex gap-2.5">
      <CalendarClock class="mt-0.5 size-4 shrink-0 text-on-surface-muted" aria-hidden="true" />
      <span class="flex flex-col">
        <span class="font-semibold" data-testid="appointment-when">{{ when }}</span>
        <span class="text-on-surface-muted">{{ timeZone.replaceAll('_', ' ') }}</span>
      </span>
    </li>
    <li v-if="location" class="flex gap-2.5">
      <MapPin class="mt-0.5 size-4 shrink-0 text-on-surface-muted" aria-hidden="true" />
      <span class="break-words">{{ location }}</span>
    </li>
    <li v-if="name" class="flex gap-2.5">
      <User class="mt-0.5 size-4 shrink-0 text-on-surface-muted" aria-hidden="true" />
      <span class="break-words">{{ name }}</span>
    </li>
  </ul>
</template>
