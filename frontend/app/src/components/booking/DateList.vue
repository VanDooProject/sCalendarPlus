<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { ChevronRight, Globe } from '@lucide/vue'
import type { PublicBookingDateResponse } from '@scalendarplus/api-client'
import { dateRange } from '@/lib/bookingDates'

/** The dates guests can register for; full and closed ones stay listed, but cannot be picked. */
const props = defineProps<{ dates: readonly PublicBookingDateResponse[]; timeZone: string }>()
const emit = defineEmits<{ pick: [date: PublicBookingDateResponse] }>()
const { t, locale } = useI18n()

const items = computed(() =>
  props.dates.map((date) => ({
    date,
    when: dateRange(date, locale.value, props.timeZone),
    pickable: date.state === 'open' || date.state === 'waitlist',
    note:
      date.state !== 'open'
        ? t(`booking.event.states.${date.state}`)
        : date.seatsLeft === null
          ? null
          : t('booking.event.seatsLeft', { count: date.seatsLeft }),
  })),
)
</script>

<template>
  <section class="flex flex-col gap-3">
    <h2 class="font-semibold">{{ t('booking.event.pick') }}</h2>
    <ul class="flex flex-col gap-2" data-testid="booking-event-dates">
      <li v-for="{ date, when, pickable, note } in items" :key="date.key">
        <button
          type="button"
          class="flex w-full items-center gap-3 rounded-xl border border-border bg-surface-raised p-4 text-left text-sm focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-focus enabled:cursor-pointer enabled:hover:border-border-strong enabled:hover:bg-surface-hover/40 disabled:bg-surface-muted"
          :disabled="!pickable"
          @click="emit('pick', date)"
        >
          <span class="flex min-w-0 flex-1 flex-col gap-0.5">
            <span class="font-medium">{{ when }}</span>
            <span v-if="note" class="text-on-surface-muted">{{ note }}</span>
          </span>
          <ChevronRight
            v-if="pickable"
            class="size-5 shrink-0 text-on-surface-muted"
            aria-hidden="true"
          />
        </button>
      </li>
    </ul>
    <p class="flex items-center gap-1.5 text-sm text-on-surface-muted">
      <Globe class="size-4 shrink-0" aria-hidden="true" />
      {{ t('booking.timeZone') }}: {{ timeZone.replaceAll('_', ' ') }}
    </p>
  </section>
</template>
