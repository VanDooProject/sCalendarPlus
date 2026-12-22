<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { CalendarClock, MapPin, User } from '@lucide/vue'
import { dateRange } from '@/lib/bookingDates'

/** When, where and for whom, in the guest's time zone. On the clock of the language: guests have no account, so nothing asks for one. */
const props = defineProps<{
  start: string
  end: string
  timeZone: string
  location?: string | null
  name?: string
}>()
const { locale } = useI18n()

const when = computed(() => dateRange(props, locale.value, props.timeZone))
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
