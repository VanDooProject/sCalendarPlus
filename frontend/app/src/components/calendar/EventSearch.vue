<script setup lang="ts">
import { Temporal } from 'temporal-polyfill'
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { Search } from '@lucide/vue'
import type { EventResponse } from '@scalendarplus/api-client'
import { UiAlert, UiButton, UiDialog, UiField, UiInput, UiSpinner } from '@scalendarplus/ui'
import { useCalendarLayers } from '@/composables/calendars'
import { minSearchLength, useEventSearch, useOpenedResult } from '@/composables/eventSearch'
import { useSession } from '@/composables/session'
import { useClock } from '@/composables/timeFormat'
import { fallbackColor, sharedColor } from '@/lib/calendarColors'
import { errorMessage } from '@/lib/errorMessages'

/** Search button and dialog of the app shell (shortcut `/`); a result opens in the calendar. */
const { t, locale } = useI18n()
const clock = useClock()
const route = useRoute()
const router = useRouter()
const { user } = useSession()
const { layers } = useCalendarLayers()
const openedResult = useOpenedResult()

const open = ref(false)
const text = ref('')
const input = ref<InstanceType<typeof UiInput>>()
/** The text that is searched: follows the input when typing pauses. */
const query = ref('')
let timer: ReturnType<typeof setTimeout> | undefined
watch(text, (value) => {
  clearTimeout(timer)
  timer = setTimeout(() => (query.value = value), 250)
})
watch(open, (isOpen) => {
  if (isOpen) {
    // After the dialog's own initial focus (its close button): start in the input.
    void nextTick(() => requestAnimationFrame(() => input.value?.focus()))
    return
  }
  clearTimeout(timer)
  text.value = query.value = ''
})

const search = useEventSearch(query)
const tooShort = computed(() => query.value.trim().length < minSearchLength)
const items = computed(() => (tooShort.value ? [] : (search.data.value?.items ?? [])))

const timeZone = computed(() => user.value?.timeZone ?? 'UTC')

/** The event's first day in the user's zone. */
function dayOf(event: EventResponse): string {
  if (event.start.date) return event.start.date
  return Temporal.Instant.from(event.start.utc!)
    .toZonedDateTimeISO(timeZone.value)
    .toPlainDate()
    .toString()
}

function when(event: EventResponse): string {
  const day = { weekday: 'short', day: 'numeric', month: 'short', year: 'numeric' } as const
  if (event.start.date) {
    const format = new Intl.DateTimeFormat(locale.value, { ...day, timeZone: 'UTC' })
    return format.format(new Date(`${event.start.date}T00:00:00Z`))
  }
  return new Intl.DateTimeFormat(locale.value, {
    ...day,
    hour: 'numeric',
    minute: '2-digit',
    timeZone: timeZone.value,
    ...clock.value,
  }).format(new Date(event.start.utc!))
}

function source(event: EventResponse): { name: string; color: string } {
  if (event.sharedWithMe) return { name: t('calendar.sharedWithMe'), color: sharedColor }
  const layer = layers.value.find((l) => l.calendar.id === event.calendarId)
  return { name: layer?.calendar.name ?? '', color: layer?.color ?? fallbackColor }
}

async function show(event: EventResponse) {
  open.value = false
  const view = route.name === 'calendar' ? route.query.view : undefined
  await router.push({
    name: 'calendar',
    query: { ...(view ? { view } : {}), date: dayOf(event) },
  })
  openedResult.value = event
}

/** `/` opens the search unless the user is typing or a dialog or menu is open. */
function onKey(event: KeyboardEvent) {
  if (event.key !== '/' || event.defaultPrevented) return
  if (event.altKey || event.ctrlKey || event.metaKey) return
  const target = event.target as HTMLElement | null
  if (
    target?.closest('input, textarea, select, [contenteditable], [role="dialog"], [role="menu"]')
  ) {
    return
  }
  event.preventDefault()
  open.value = true
}
onMounted(() => window.addEventListener('keydown', onKey))
onBeforeUnmount(() => {
  window.removeEventListener('keydown', onKey)
  clearTimeout(timer)
})
</script>

<template>
  <UiButton
    variant="ghost"
    size="icon"
    :aria-label="t('search.open')"
    aria-keyshortcuts="/"
    data-testid="event-search-open"
    @click="open = true"
  >
    <Search class="size-5" aria-hidden="true" />
  </UiButton>
  <UiDialog
    v-model:open="open"
    :title="t('search.title')"
    :close-label="t('common.close')"
    size="lg"
    testid="event-search"
  >
    <div class="flex flex-col gap-4">
      <UiField :label="t('search.label')" hide-label>
        <UiInput
          ref="input"
          v-model="text"
          type="search"
          maxlength="200"
          autocomplete="off"
          :placeholder="t('search.placeholder')"
          data-testid="event-search-input"
        >
          <template #leading><Search class="size-4" aria-hidden="true" /></template>
          <template v-if="search.isFetching.value" #trailing>
            <UiSpinner class="size-4 text-on-surface-muted" :label="t('common.loading')" />
          </template>
        </UiInput>
      </UiField>

      <UiAlert v-if="search.isError.value && !tooShort" variant="danger" role="alert">
        {{ t('search.error') }} {{ errorMessage(t, search.error.value) }}
      </UiAlert>
      <p
        v-else
        role="status"
        class="text-sm text-on-surface-muted"
        :class="items.length ? 'sr-only' : ''"
        data-testid="event-search-status"
      >
        <template v-if="tooShort">{{ t('search.hint') }}</template>
        <template v-else-if="items.length">{{
          t('search.results', { n: items.length }, items.length)
        }}</template>
        <template v-else-if="search.isSuccess.value && !search.isFetching.value">{{
          t('search.none', { query: query.trim() })
        }}</template>
      </p>

      <ul v-if="items.length" class="-mx-2 flex flex-col" data-testid="event-search-results">
        <li v-for="event in items" :key="event.occurrenceId ?? event.id">
          <button
            type="button"
            class="flex w-full items-start gap-3 rounded-lg px-2 py-2 text-left text-sm hover:bg-surface-hover focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-focus"
            @click="show(event)"
          >
            <svg viewBox="0 0 16 16" class="mt-0.5 size-4 shrink-0" aria-hidden="true">
              <rect x="2" y="2" width="12" height="12" rx="3.5" :fill="source(event).color" />
            </svg>
            <span class="flex min-w-0 flex-col">
              <span class="truncate font-medium">{{ event.title }}</span>
              <span class="text-on-surface-muted">{{ when(event) }}</span>
              <span class="truncate text-on-surface-muted">{{
                [source(event).name, event.location].filter(Boolean).join(' · ')
              }}</span>
            </span>
          </button>
        </li>
      </ul>
      <p
        v-if="items.length && search.data.value?.truncated"
        class="text-sm text-on-surface-muted"
        data-testid="event-search-truncated"
      >
        {{ t('search.truncated', { n: items.length }) }}
      </p>
    </div>
  </UiDialog>
</template>
