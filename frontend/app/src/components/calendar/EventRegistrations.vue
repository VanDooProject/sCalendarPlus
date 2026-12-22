<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQuery } from '@tanstack/vue-query'
import type { EventResponse } from '@scalendarplus/api-client'
import { api } from '@/api'
import TextLink from '@/components/TextLink.vue'
import { bookingKeys } from '@/composables/booking'
import { call } from '@/lib/apiError'

/** Guests who registered for the event on a booking page; nothing for all other events. */
const props = defineProps<{ event: EventResponse }>()
const { t } = useI18n()

const query = useQuery(
  computed(() => ({
    queryKey: bookingKeys.ofEvent(props.event.id, props.event.recurrenceId),
    queryFn: async () =>
      (
        await call(
          api.GET('/api/v1/events/{id}/registrations', {
            params: {
              path: { id: props.event.id },
              query: { recurrenceId: props.event.recurrenceId ?? undefined },
            },
          }),
        )
      ).data,
    // Additional information: without it the dialog is still complete.
    retry: false,
  })),
)
const data = computed(() => (query.data.value?.pageId ? query.data.value : null))
</script>

<template>
  <section
    v-if="data?.date"
    class="mt-3 flex flex-col gap-1 border-t border-border pt-3 text-sm"
    :aria-label="t('bookingPages.tabs.registrations')"
    data-testid="event-registrations"
  >
    <h3 class="font-medium">{{ t('bookingPages.tabs.registrations') }}</h3>
    <span>
      {{
        data.date.maxAttendees === null
          ? t('bookingPages.dates.confirmed', { count: data.date.confirmed })
          : t('bookingPages.dates.confirmedOf', {
              count: data.date.confirmed,
              max: data.date.maxAttendees,
            })
      }}
      <template v-if="data.date.pending > 0">
        · {{ t('bookingPages.dates.pending', { count: data.date.pending }) }}
      </template>
      <template v-if="data.date.waitlisted > 0">
        · {{ t('bookingPages.dates.waitlisted', { count: data.date.waitlisted }) }}
      </template>
    </span>
    <ul
      v-if="data.names?.length"
      class="max-h-40 overflow-y-auto text-on-surface-muted"
      :aria-label="t('bookingPages.tabs.registrations')"
      tabindex="0"
      data-testid="event-registration-names"
    >
      <li v-for="(name, i) in data.names" :key="i" class="break-words">{{ name }}</li>
    </ul>
    <TextLink
      v-if="data.canManage"
      class="w-fit"
      :to="{
        name: 'booking-appointments',
        params: { pageId: data.pageId! },
        query: { date: data.date.key },
      }"
    >
      {{ t('bookingPages.dates.manage') }}
    </TextLink>
  </section>
</template>
