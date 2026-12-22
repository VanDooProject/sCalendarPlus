<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { CalendarClock, ChevronRight, Plus } from '@lucide/vue'
import { UiButton } from '@scalenderplus/ui'
import EmptyState from '@/components/EmptyState.vue'
import PageHeader from '@/components/PageHeader.vue'
import { useBookingPages } from '@/composables/booking'
import { useCalendars } from '@/composables/calendars'

/** The booking pages of the calendars I manage. */
const { t } = useI18n()
const pages = useBookingPages()
const calendars = useCalendars()
const calendarName = computed(
  () => (id: string) => calendars.data.value?.find((c) => c.id === id)?.name ?? '',
)
</script>

<template>
  <div class="mx-auto flex max-w-5xl flex-col gap-6">
    <PageHeader :title="t('nav.booking')" :description="t('bookingPages.intro')">
      <template v-if="pages.data.value?.length" #actions>
        <UiButton as-child>
          <RouterLink :to="{ name: 'booking-new' }" data-testid="booking-new">
            <Plus class="size-4" aria-hidden="true" />{{ t('bookingPages.new') }}
          </RouterLink>
        </UiButton>
      </template>
    </PageHeader>

    <div v-if="pages.isPending.value" class="flex flex-col gap-3" aria-hidden="true">
      <div v-for="i in 2" :key="i" class="h-20 animate-pulse rounded-2xl bg-surface-hover" />
    </div>
    <div
      v-else-if="pages.isError.value"
      class="flex flex-col items-start gap-3 rounded-2xl border border-border bg-surface-raised p-5 text-sm"
      role="alert"
    >
      <p>{{ t('bookingPages.loadError') }}</p>
      <UiButton variant="secondary" size="sm" @click="pages.refetch()">
        {{ t('common.retry') }}
      </UiButton>
    </div>
    <EmptyState
      v-else-if="pages.data.value?.length === 0"
      :title="t('bookingPages.emptyTitle')"
      :description="t('bookingPages.emptyText')"
    >
      <template #icon><CalendarClock aria-hidden="true" /></template>
      <UiButton as-child>
        <RouterLink :to="{ name: 'booking-new' }" data-testid="booking-new">
          <Plus class="size-4" aria-hidden="true" />{{ t('bookingPages.new') }}
        </RouterLink>
      </UiButton>
    </EmptyState>

    <ul v-else class="flex flex-col gap-3" data-testid="booking-page-list">
      <li v-for="page in pages.data.value" :key="page.id">
        <RouterLink
          :to="{
            name: page.kind === 'event' ? 'booking-dates' : 'booking-appointments',
            params: { pageId: page.id },
          }"
          class="group flex items-center gap-4 rounded-2xl border border-border bg-surface-raised p-5 shadow-xs transition-colors hover:border-border-strong hover:bg-surface-hover/40 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-focus"
        >
          <span class="flex min-w-0 flex-1 flex-col gap-1">
            <span class="flex items-center gap-2">
              <span class="truncate font-semibold">{{ page.title }}</span>
              <span
                v-if="page.takenDownAt || !page.active"
                class="shrink-0 rounded-full bg-surface-hover px-2 py-0.5 text-xs font-medium text-on-surface-muted"
              >
                {{ t(page.takenDownAt ? 'bookingPages.takenDown' : 'bookingPages.inactive') }}
              </span>
            </span>
            <span class="truncate text-sm text-on-surface-muted">
              {{ calendarName(page.calendarId) }} ·
              {{
                page.kind === 'event'
                  ? t('bookingPages.kinds.event')
                  : t('booking.minutes', { count: page.durationMinutes })
              }}
              · /book/{{ page.slug }}
            </span>
          </span>
          <ChevronRight class="size-5 shrink-0 text-on-surface-muted" aria-hidden="true" />
        </RouterLink>
      </li>
    </ul>
  </div>
</template>
