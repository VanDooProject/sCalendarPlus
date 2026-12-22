<script setup lang="ts">
import { computed, nextTick, onActivated, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink, useRoute } from 'vue-router'
import { keepPreviousData, useQuery } from '@tanstack/vue-query'
import FullCalendar from '@fullcalendar/vue3'
import type {
  CalendarOptions,
  EventClickInfo,
  EventDisplayInfo,
  MountInfo,
} from '@fullcalendar/vue3'
import classicTheme from '@fullcalendar/vue3/themes/classic'
import dayGridPlugin from '@fullcalendar/vue3/daygrid'
import listPlugin from '@fullcalendar/vue3/list'
import interactionPlugin from '@fullcalendar/vue3/interaction'
import deLocale from '@fullcalendar/vue3/locales/de'
import '@fullcalendar/vue3/skeleton.css'
import '@fullcalendar/vue3/themes/classic/theme.css'
import '@/views/calendar/calendar.css'
import {
  ArrowLeft,
  CalendarX,
  ChevronLeft,
  ChevronRight,
  Clock,
  MapPin,
  UserPlus,
} from '@lucide/vue'
import type { EmbeddedEventResponse } from '@scalendarplus/api-client'
import { UiAlert, UiButton, UiSpinner } from '@scalendarplus/ui'
import { api } from '@/api'
import AuthHeading from '@/components/AuthHeading.vue'
import FormAlert from '@/components/FormAlert.vue'
import { useBrand } from '@/config'
import { ApiError, call } from '@/lib/apiError'
import { firstDayOf, fullCalendarViews, shiftDate, today, visibleRange } from '@/lib/calendarView'
import { embedOption } from '@/lib/embed'
import {
  canRegister,
  parseWidgetView,
  registrationRoute,
  toWidgetEvent,
  widgetViews,
  type WidgetView,
} from '@/lib/embeddedCalendar'
import { errorMessage, isApiError } from '@/lib/errorMessages'
import { formatWhen } from '@/lib/eventTimes'

/**
 * A calendar inside another website (docs/architecture/embed.md): read-only, for visitors without
 * an account, through a share link whose secret is the URL fragment. Event details
 * replace the calendar instead of opening a dialog, which could land outside the visible part of a
 * tall frame. Times are those of the calendar's zone, not the visitor's: that is where it happens.
 */
const { t, locale } = useI18n()
const brand = useBrand()
// The route as opened: this view stays alive while the frame shows a booking page.
const route = { ...useRoute() }
/** Anything else than a secret would not make it into a header; an empty one answers 404. */
const token = /^#([\w-]+)$/.exec(route.hash)?.[1] ?? ''
const header = { 'X-Share-Token': token }
const retry = (count: number, error: unknown) => !(error instanceof ApiError) && count < 2
const firstDay = firstDayOf(undefined)
const appUrl = location.origin
/** The report form in a new tab, filled in with this page's address (the fragment never reaches a server). */
const reportUrl = `${appUrl}/report-abuse#url=${encodeURIComponent(`${appUrl}/embed/calendar#${token}`)}`

const calendar = useQuery({
  queryKey: ['embed', token],
  queryFn: async () => (await call(api.GET('/api/v1/embed/calendar', { params: { header } }))).data,
  retry,
})
const timeZone = computed(() => calendar.data.value?.timeZone ?? 'UTC')

/** A grid of seven columns is unreadable in a narrow column of a website. */
const compact = window.matchMedia?.('(max-width: 639px)').matches ?? false
const view = ref<WidgetView>(parseWidgetView(embedOption('view')) ?? (compact ? 'agenda' : 'month'))
const chosen = shallowRef<ReturnType<typeof today> | null>(null)
const date = computed(() => chosen.value ?? today(timeZone.value))
const step = (direction: 1 | -1) => (chosen.value = shiftDate(view.value, date.value, direction))

const range = computed(() => visibleRange(view.value, date.value, firstDay, timeZone.value))
const events = useQuery({
  queryKey: computed(() => ['embed', token, 'events', range.value, timeZone.value]),
  queryFn: async () =>
    (
      await call(
        api.GET('/api/v1/embed/calendar/events', {
          params: { header, query: { ...range.value, timeZone: timeZone.value } },
        }),
      )
    ).data,
  enabled: computed(() => calendar.isSuccess.value),
  placeholderData: keepPreviousData,
  retry,
})

/** Also when the link is revoked while the page is open. */
const gone = computed(() =>
  [calendar.error.value, events.error.value].some((e) => isApiError(e, 'not_found')),
)

// What replaces the calendar; back returns the focus to where it was.
const selected = shallowRef<EmbeddedEventResponse | null>(null)
const registration = computed(() => {
  const found = selected.value?.registration
  if (!found) return null
  const { state, seatsLeft, requiresApproval } = found
  return {
    note:
      state !== 'open'
        ? t(`booking.event.states.${state}`)
        : seatsLeft === null
          ? null
          : t('booking.event.seatsLeft', { count: seatsLeft }),
    action: t(
      `booking.event.${state === 'waitlist' ? 'joinWaitlist' : requiresApproval ? 'request' : 'submit'}`,
    ),
  }
})
const heading = ref<HTMLElement>()
const nav = ref<HTMLElement>()
watch(selected, async (open, before) => {
  if (open?.id === before?.id) return
  await nextTick()
  ;(open ? heading.value : nav.value)?.focus()
})

// Back from a booking page: the places may have changed.
let opened = false
onActivated(async () => {
  if (!opened) return void (opened = true)
  await nextTick()
  ;(selected.value ? heading.value : nav.value)?.focus()
  const { data } = await events.refetch()
  const id = selected.value?.id
  if (id) selected.value = data?.items.find((e) => e.id === id) ?? selected.value
})

const title = ref('')
const calendarRef = ref<InstanceType<typeof FullCalendar> | null>(null)
watch([view, date], ([v, d]) =>
  calendarRef.value?.getApi().changeView(fullCalendarViews[v], d.toString()),
)

const options = computed<CalendarOptions>(() => ({
  plugins: [classicTheme, dayGridPlugin, listPlugin, interactionPlugin],
  initialView: fullCalendarViews[view.value],
  initialDate: date.value.toString(),
  headerToolbar: false,
  timeZone: timeZone.value,
  firstDay,
  locale: locale.value === 'de' ? deLocale : 'en',
  height: 'auto',
  events: calendar.data.value
    ? (events.data.value?.items ?? []).map((e) => toWidgetEvent(e, calendar.data.value!))
    : [],
  eventInteractive: true,
  dayMaxEvents: 4,
  eventTimeFormat: { hour: 'numeric', minute: '2-digit' },
  allDayText: t('calendar.allDay'),
  noEventsContent: t('calendar.emptyRange'),
  datesSet: (info) => {
    title.value = info.view.title
  },
  eventClick: (info: EventClickInfo) => {
    info.jsEvent.preventDefault()
    const props = info.event.extendedProps as ReturnType<typeof toWidgetEvent>['extendedProps']
    if (!props.busy) selected.value = props.source
  },
  eventDidMount: (info: MountInfo<EventDisplayInfo>) => {
    // As in CalendarView: the list view's roles are an ARIA error, and busy events open nothing.
    const parent = info.el.parentElement
    if (parent?.getAttribute('role') === 'list' && info.el.getAttribute('role') !== 'listitem') {
      parent.removeAttribute('role')
      parent.removeAttribute('aria-label')
    }
    if (info.event.extendedProps.busy) {
      info.el.removeAttribute('tabindex')
      info.el.removeAttribute('href')
      // Named by what it shows: the time and "Busy".
      info.el.removeAttribute('aria-label')
    }
    info.el.setAttribute(
      'data-testid',
      info.event.extendedProps.busy ? 'busy-event' : 'widget-event',
    )
  },
}))

const zoneDiffers = computed(
  () => Intl.DateTimeFormat().resolvedOptions().timeZone !== timeZone.value,
)
</script>

<template>
  <AuthHeading
    v-if="gone"
    :title="t('widget.notFoundTitle')"
    :description="t('widget.notFoundText')"
  >
    <template #icon><CalendarX aria-hidden="true" /></template>
  </AuthHeading>
  <UiSpinner
    v-else-if="calendar.isPending.value"
    class="mx-auto my-16 size-6 text-on-surface-muted"
    :label="t('common.loading')"
  />
  <FormAlert v-else-if="calendar.isError.value" :message="errorMessage(t, calendar.error.value)" />
  <div v-else class="flex flex-col gap-4" data-testid="widget">
    <template v-if="selected">
      <UiButton
        variant="ghost"
        size="sm"
        class="self-start"
        data-testid="widget-back"
        @click="selected = null"
      >
        <ArrowLeft class="size-4" aria-hidden="true" />{{ t('widget.back') }}
      </UiButton>
      <h1 ref="heading" tabindex="-1" class="text-xl font-semibold break-words outline-none">
        {{ selected.title }}
      </h1>
      <div class="flex flex-col gap-3 text-sm" data-testid="widget-details">
        <p
          v-if="selected.status === 'cancelled' || selected.status === 'tentative'"
          class="font-medium"
        >
          {{ t(`widget.${selected.status === 'cancelled' ? 'cancelled' : 'tentative'}`) }}
        </p>
        <p class="flex items-start gap-3">
          <Clock class="mt-0.5 size-4 shrink-0 text-on-surface-muted" aria-hidden="true" />
          {{ formatWhen(selected, timeZone, locale) }}
        </p>
        <p v-if="selected.location" class="flex items-start gap-3">
          <MapPin class="mt-0.5 size-4 shrink-0 text-on-surface-muted" aria-hidden="true" />
          <span class="min-w-0 break-words">{{ selected.location }}</span>
        </p>
        <p v-if="selected.description" class="break-words whitespace-pre-line">
          {{ selected.description }}
        </p>
        <div
          v-if="registration"
          class="flex flex-col items-start gap-2"
          data-testid="widget-registration"
        >
          <p v-if="registration.note">{{ registration.note }}</p>
          <UiButton v-if="canRegister(selected)" as-child>
            <RouterLink :to="registrationRoute(selected, route)" data-testid="widget-register">
              {{ registration.action }}
            </RouterLink>
          </UiButton>
        </div>
        <a
          v-if="selected.url"
          :href="selected.url"
          target="_blank"
          rel="noopener noreferrer nofollow ugc"
          class="self-start font-medium text-primary underline-offset-2 hover:underline"
        >
          {{ t('widget.link') }}
        </a>
      </div>
    </template>
    <template v-else>
      <div class="flex flex-wrap items-center justify-between gap-3">
        <div ref="nav" tabindex="-1" class="min-w-0 outline-none">
          <h1 class="truncate text-xl font-semibold tracking-tight">
            {{ calendar.data.value?.name }}
          </h1>
          <p class="text-sm text-on-surface-muted" aria-live="polite" data-testid="widget-title">
            {{ title }}
          </p>
        </div>
        <div class="flex items-center gap-1">
          <UiSpinner
            v-if="events.isFetching.value"
            class="size-4 text-on-surface-muted"
            :label="t('common.loading')"
          />
          <UiButton
            variant="ghost"
            size="icon"
            :aria-label="t('calendar.previous')"
            data-testid="widget-prev"
            @click="step(-1)"
          >
            <ChevronLeft class="size-5" aria-hidden="true" />
          </UiButton>
          <UiButton variant="secondary" size="sm" @click="chosen = null">
            {{ t('calendar.today') }}
          </UiButton>
          <UiButton
            variant="ghost"
            size="icon"
            :aria-label="t('calendar.next')"
            data-testid="widget-next"
            @click="step(1)"
          >
            <ChevronRight class="size-5" aria-hidden="true" />
          </UiButton>
          <div
            role="radiogroup"
            :aria-label="t('calendar.viewLabel')"
            class="ml-1 inline-flex rounded-lg border border-border bg-surface-muted p-0.5"
          >
            <button
              v-for="v in widgetViews"
              :key="v"
              type="button"
              role="radio"
              :aria-checked="view === v"
              :data-testid="`widget-view-${v}`"
              class="h-8 rounded-md px-3 text-sm font-medium focus-visible:outline-2 focus-visible:outline-focus"
              :class="
                view === v
                  ? 'bg-surface-raised text-on-surface shadow-sm'
                  : 'text-on-surface-muted hover:text-on-surface'
              "
              @click="view = v"
            >
              {{ t(`calendar.views.${v}`) }}
            </button>
          </div>
        </div>
      </div>
      <FormAlert v-if="events.isError.value" :message="errorMessage(t, events.error.value)" />
      <UiAlert v-if="events.data.value?.truncated" variant="warning">
        {{ t('calendar.truncated') }}
      </UiAlert>
      <div class="scal-calendar min-w-0" :data-view="view" data-testid="widget-calendar">
        <FullCalendar ref="calendarRef" :options="options">
          <template #eventContent="arg">
            <span v-if="arg.event.extendedProps.busy" class="scal-event-busy">
              {{ arg.timeText }} {{ t('calendar.busy') }}
            </span>
            <span v-else class="scal-event-content">
              <span v-if="arg.timeText && !arg.event.allDay" class="scal-event-time">
                {{ arg.timeText }}
              </span>
              <span
                class="scal-event-title"
                :class="{ 'line-through': arg.event.extendedProps.source?.status === 'cancelled' }"
              >
                {{ arg.event.title }}
              </span>
              <template v-if="canRegister(arg.event.extendedProps.source)">
                <UserPlus class="size-3 shrink-0" aria-hidden="true" />
                <span class="sr-only">{{ t('widget.registration') }}</span>
              </template>
            </span>
          </template>
        </FullCalendar>
      </div>
    </template>
    <footer class="flex flex-wrap items-center gap-x-4 gap-y-1 text-xs text-on-surface-muted">
      <span v-if="zoneDiffers" data-testid="widget-zone">
        {{ t('widget.timeZone', { zone: timeZone.replaceAll('_', ' ') }) }}
      </span>
      <a
        v-if="calendar.data.value?.poweredBy"
        :href="appUrl"
        target="_blank"
        rel="noopener"
        class="underline-offset-2 hover:underline"
        data-testid="widget-powered-by"
      >
        {{ t('widget.poweredBy', { name: brand.name }) }}
      </a>
      <a
        :href="reportUrl"
        target="_blank"
        rel="noopener noreferrer"
        class="underline-offset-2 hover:underline"
        data-testid="widget-report"
      >
        {{ t('widget.report') }}
      </a>
    </footer>
  </div>
</template>
