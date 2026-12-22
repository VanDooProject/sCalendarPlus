<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import { ArrowLeft, Copy, ExternalLink, SearchX } from '@lucide/vue'
import { UiAlert, UiButton } from '@scalendarplus/ui'
import EmptyState from '@/components/EmptyState.vue'
import { useDateTime } from '@/composables/admin'
import { useBookingPage } from '@/composables/booking'
import { provideBookingPage } from '@/composables/currentBookingPage'
import { isApiError } from '@/lib/errorMessages'

/** A booking page of a calendar I manage: appointments, settings, link and embedding. */
const { t } = useI18n()
const route = useRoute()
const dateTime = useDateTime()
const id = computed(() => String(route.params.pageId ?? ''))
const query = useBookingPage(id)
const page = computed(() => query.data.value?.page ?? null)

provideBookingPage({
  // The child views render only once the page is loaded.
  page: computed(() => page.value!),
  etag: computed(() => query.data.value?.etag ?? '*'),
})

const isEvent = computed(() => page.value?.kind === 'event')
const tabs = computed(() =>
  isEvent.value
    ? (['dates', 'appointments', 'form', 'settings', 'share'] as const)
    : (['appointments', 'form', 'settings', 'share'] as const),
)
</script>

<template>
  <div
    class="mx-auto flex flex-col gap-6"
    :class="route.name === 'booking-form' ? 'max-w-6xl' : 'max-w-4xl'"
  >
    <RouterLink
      :to="{ name: 'booking' }"
      class="inline-flex w-fit items-center gap-1.5 rounded-md text-sm font-medium text-on-surface-muted hover:text-on-surface focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-focus"
    >
      <ArrowLeft class="size-4" aria-hidden="true" />{{ t('bookingPages.back') }}
    </RouterLink>

    <div v-if="query.isPending.value" class="flex flex-col gap-3" aria-hidden="true">
      <div class="h-8 w-56 animate-pulse rounded bg-surface-hover" />
      <div class="h-48 animate-pulse rounded-2xl bg-surface-hover" />
    </div>
    <template v-else-if="isApiError(query.error.value, 'not_found', 'insufficient_permission')">
      <h1 class="sr-only">{{ t('bookingPages.notFoundTitle') }}</h1>
      <EmptyState
        :title="t('bookingPages.notFoundTitle')"
        :description="t('bookingPages.notFoundText')"
      >
        <template #icon><SearchX aria-hidden="true" /></template>
      </EmptyState>
    </template>
    <div
      v-else-if="!page"
      class="flex flex-col items-start gap-3 rounded-2xl border border-border bg-surface-raised p-5 text-sm"
      role="alert"
    >
      <h1 class="sr-only">{{ t('nav.booking') }}</h1>
      <p>{{ t('bookingPages.loadError') }}</p>
      <UiButton variant="secondary" size="sm" @click="query.refetch()">
        {{ t('common.retry') }}
      </UiButton>
    </div>

    <template v-else>
      <header class="flex flex-wrap items-center justify-between gap-3">
        <div class="flex min-w-0 flex-wrap items-center gap-3">
          <h1
            class="text-2xl font-semibold tracking-tight break-words"
            data-testid="booking-page-heading"
          >
            {{ page.title }}
          </h1>
          <span
            v-if="page.takenDownAt || !page.active"
            class="rounded-full bg-surface-hover px-2 py-0.5 text-xs font-medium text-on-surface-muted"
          >
            {{ t(page.takenDownAt ? 'bookingPages.takenDown' : 'bookingPages.inactive') }}
          </span>
        </div>
        <div class="flex flex-wrap gap-2">
          <UiButton v-if="!page.takenDownAt" as-child variant="ghost">
            <RouterLink
              :to="{ name: 'booking-new', query: { copy: id } }"
              data-testid="booking-page-copy"
            >
              <Copy class="size-4" aria-hidden="true" />{{ t('bookingPages.duplicate') }}
            </RouterLink>
          </UiButton>
          <UiButton v-if="page.active && !page.takenDownAt" as-child variant="secondary">
            <a :href="page.url" target="_blank" rel="noopener">
              <ExternalLink class="size-4" aria-hidden="true" />{{ t('bookingPages.open') }}
            </a>
          </UiButton>
        </div>
      </header>
      <UiAlert v-if="page.takenDownAt" variant="warning" data-testid="booking-page-taken-down">
        {{ t('bookingPages.takenDownText', { when: dateTime(page.takenDownAt) }) }}
      </UiAlert>

      <nav :aria-label="t('bookingPages.tabs.label')" class="border-b border-border">
        <ul class="-mb-px flex gap-6 overflow-x-auto">
          <li v-for="tab in tabs" :key="tab">
            <RouterLink
              :to="{ name: `booking-${tab}`, params: { pageId: id } }"
              :data-testid="`tab-${tab}`"
              class="inline-flex h-11 items-center border-b-2 border-transparent text-sm font-medium whitespace-nowrap text-on-surface-muted transition-colors hover:border-border-strong hover:text-on-surface focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-focus"
              exact-active-class="!border-primary !text-on-surface"
            >
              {{
                t(
                  tab === 'appointments' && isEvent
                    ? 'bookingPages.tabs.registrations'
                    : `bookingPages.tabs.${tab}`,
                )
              }}
            </RouterLink>
          </li>
        </ul>
      </nav>

      <!-- Kept alive: unsaved settings survive a look at the other tabs. -->
      <RouterView v-slot="{ Component }">
        <KeepAlive><component :is="Component" :key="`${id}-${String(route.name)}`" /></KeepAlive>
      </RouterView>
    </template>
  </div>
</template>
