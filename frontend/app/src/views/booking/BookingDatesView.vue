<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQueryClient } from '@tanstack/vue-query'
import { CalendarPlus, Link, Plus, Repeat, Users } from '@lucide/vue'
import type { BookingDateResponse, BookingDatesResponse } from '@scalenderplus/api-client'
import {
  UiAlert,
  UiButton,
  UiDialog,
  UiField,
  UiInput,
  UiTextarea,
  useToast,
} from '@scalenderplus/ui'
import { api } from '@/api'
import EmptyState from '@/components/EmptyState.vue'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import AddDateDialog from '@/components/booking/AddDateDialog.vue'
import { bookingKeys, useBookingDates } from '@/composables/booking'
import { useCurrentBookingPage } from '@/composables/currentBookingPage'
import { call } from '@/lib/apiError'
import { useClock } from '@/composables/timeFormat'
import { dateRange } from '@/lib/bookingDates'
import { number, rangeError } from '@/lib/bookingPage'
import { calendarErrorMessage } from '@/lib/calendarLevels'
import { errorMessage } from '@/lib/errorMessages'

type LinkedEvent = BookingDatesResponse['events'][number]

/** The events guests can register for, their dates and how full they are. */
const { t, locale } = useI18n()
const toast = useToast()
const queryClient = useQueryClient()
const { page } = useCurrentBookingPage()
const query = useBookingDates(computed(() => page.value.id))
const events = computed(() => query.data.value?.events ?? [])
const dates = computed(() => query.data.value?.items ?? [])
const clock = useClock()
const when = (date: BookingDateResponse) =>
  dateRange(date, locale.value, page.value.timeZone, clock.value)
const upcoming = (date: BookingDateResponse) =>
  !date.cancelled && new Date(date.start).getTime() > Date.now()

const adding = ref(false)

async function copyLink(date: BookingDateResponse) {
  try {
    await navigator.clipboard.writeText(date.url)
    toast.success(t('common.copied'))
  } catch {
    toast.error(t('groups.invites.copyFailed'))
  }
}

/** One dialog at a time: cancel a date, change an event's maximum, or take an event off the page. */
type Action =
  { type: 'cancel'; date: BookingDateResponse } | { type: 'max' | 'unlink'; event: LinkedEvent }
const action = ref<Action | null>(null)
const open = computed({
  get: () => action.value !== null,
  set: (value) => {
    if (!value) action.value = null
  },
})
const text = ref('')
const inputError = ref<string>()
const formError = ref<string | null>(null)
const pending = ref(false)
function ask(next: Action) {
  text.value = next.type === 'max' ? String(next.event.maxAttendees ?? '') : ''
  inputError.value = undefined
  formError.value = null
  action.value = next
}

async function confirm() {
  const current = action.value
  if (!current) return
  const { id } = page.value
  if (current.type === 'max') {
    const error = rangeError(text.value, 1, 10_000, { optional: true })
    inputError.value = error ? t(`bookingPages.errors.${error.key}`, error.params ?? {}) : undefined
    if (error) return
  }
  pending.value = true
  formError.value = null
  try {
    if (current.type === 'cancel') {
      await call(
        api.POST('/api/v1/booking-pages/{id}/dates/cancel', {
          params: { path: { id } },
          body: { date: current.date.key, message: text.value.trim() || null },
        }),
      )
    } else {
      const params = { path: { id, eventId: current.event.eventId } }
      await (current.type === 'max'
        ? call(
            api.PUT('/api/v1/booking-pages/{id}/events/{eventId}', {
              params,
              body: { maxAttendees: number(text.value) },
            }),
          )
        : call(api.DELETE('/api/v1/booking-pages/{id}/events/{eventId}', { params })))
    }
    toast.success(t(`bookingPages.dates.${current.type}Done`))
    action.value = null
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: bookingKeys.dates(id) }),
      queryClient.invalidateQueries({ queryKey: bookingKeys.bookings(id) }),
      queryClient.invalidateQueries({ queryKey: ['events'] }),
    ])
  } catch (error) {
    formError.value = calendarErrorMessage(t, error)
  } finally {
    pending.value = false
  }
}
</script>

<template>
  <div class="flex flex-col gap-6">
    <div v-if="query.isPending.value" class="flex flex-col gap-3" aria-hidden="true">
      <div v-for="i in 3" :key="i" class="h-24 animate-pulse rounded-2xl bg-surface-hover" />
    </div>
    <div
      v-else-if="query.isError.value"
      class="flex flex-col items-start gap-3 rounded-2xl border border-border bg-surface-raised p-5 text-sm"
      role="alert"
    >
      <p>{{ errorMessage(t, query.error.value) }}</p>
      <UiButton variant="secondary" size="sm" @click="query.refetch()">
        {{ t('common.retry') }}
      </UiButton>
    </div>
    <EmptyState
      v-else-if="events.length === 0 && dates.length === 0"
      :title="t('bookingPages.dates.emptyTitle')"
      :description="t('bookingPages.dates.emptyText')"
    >
      <template #icon><CalendarPlus aria-hidden="true" /></template>
      <UiButton data-testid="booking-date-new" @click="adding = true">
        <Plus class="size-4" aria-hidden="true" />{{ t('bookingPages.dates.add') }}
      </UiButton>
    </EmptyState>
    <template v-else>
      <UiButton class="self-start" data-testid="booking-date-new" @click="adding = true">
        <Plus class="size-4" aria-hidden="true" />{{ t('bookingPages.dates.add') }}
      </UiButton>
      <p v-if="dates.length === 0" class="text-sm text-on-surface-muted">
        {{ t('bookingPages.dates.none') }}
      </p>
      <ul v-else class="flex flex-col gap-3" data-testid="booking-dates">
        <li
          v-for="date in dates"
          :key="date.key"
          class="flex flex-col gap-3 rounded-2xl border border-border bg-surface-raised p-5 shadow-xs"
          :data-testid="`booking-date-${date.key}`"
        >
          <div class="flex flex-wrap items-start justify-between gap-2">
            <div class="flex min-w-0 flex-col gap-1">
              <h2 class="font-semibold break-words" :class="{ 'line-through': date.cancelled }">
                {{ when(date) }}
              </h2>
              <p class="text-sm break-words text-on-surface-muted">{{ date.title }}</p>
            </div>
            <span
              class="rounded-full bg-surface-hover px-2 py-0.5 text-xs font-medium text-on-surface-muted"
            >
              {{ t(`bookingPages.dates.states.${date.cancelled ? 'cancelled' : date.state}`) }}
            </span>
          </div>
          <p class="text-sm">
            {{
              date.maxAttendees === null
                ? t('bookingPages.dates.confirmed', { count: date.confirmed })
                : t('bookingPages.dates.confirmedOf', {
                    count: date.confirmed,
                    max: date.maxAttendees,
                  })
            }}
            <span v-if="date.pending > 0" class="font-medium">
              · {{ t('bookingPages.dates.pending', { count: date.pending }) }}
            </span>
            <span v-if="date.waitlisted > 0">
              · {{ t('bookingPages.dates.waitlisted', { count: date.waitlisted }) }}
            </span>
          </p>
          <div class="flex flex-wrap gap-2">
            <UiButton as-child variant="secondary" size="sm">
              <RouterLink
                :to="{
                  name: 'booking-appointments',
                  params: { pageId: page.id },
                  query: { date: date.key },
                }"
                :aria-label="`${t('bookingPages.tabs.registrations')}: ${when(date)}`"
                data-testid="booking-date-guests"
              >
                <Users class="size-4" aria-hidden="true" />{{
                  t('bookingPages.tabs.registrations')
                }}
              </RouterLink>
            </UiButton>
            <template v-if="upcoming(date)">
              <UiButton
                variant="ghost"
                size="sm"
                :aria-label="`${t('bookingPages.dates.copyLink')}: ${when(date)}`"
                data-testid="booking-date-link"
                @click="copyLink(date)"
              >
                <Link class="size-4" aria-hidden="true" />{{ t('bookingPages.dates.copyLink') }}
              </UiButton>
              <UiButton
                variant="ghost"
                size="sm"
                :aria-label="`${t('bookingPages.dates.cancel')}: ${when(date)}`"
                data-testid="booking-date-cancel"
                @click="ask({ type: 'cancel', date })"
              >
                {{ t('bookingPages.dates.cancel') }}
              </UiButton>
            </template>
          </div>
        </li>
      </ul>
      <p v-if="query.data.value?.truncated" class="text-sm text-on-surface-muted">
        {{ t('bookingPages.dates.truncated') }}
      </p>

      <SettingsCard
        v-if="events.length > 0"
        :title="t('bookingPages.dates.events')"
        :description="t('bookingPages.dates.eventsText')"
      >
        <ul class="flex flex-col divide-y divide-border">
          <li
            v-for="event in events"
            :key="event.eventId"
            class="flex flex-col gap-2 py-3 first:pt-0 last:pb-0"
          >
            <div class="flex flex-wrap items-center justify-between gap-2">
              <div class="flex min-w-0 flex-col">
                <span class="flex items-center gap-1.5 text-sm font-medium break-words">
                  {{ event.title }}
                  <Repeat
                    v-if="event.recurring"
                    class="size-3.5 shrink-0 text-on-surface-muted"
                    :aria-label="t('calendar.details.recurring')"
                    role="img"
                  />
                </span>
                <span class="text-sm text-on-surface-muted">
                  {{
                    (event.maxAttendees ?? page.maxAttendees) === null
                      ? t('bookingPages.dates.unlimited')
                      : t('bookingPages.dates.places', {
                          count: event.maxAttendees ?? page.maxAttendees ?? 0,
                        })
                  }}
                </span>
              </div>
              <div class="flex gap-1">
                <UiButton
                  variant="ghost"
                  size="sm"
                  :aria-label="`${t('bookingPages.dates.max')}: ${event.title}`"
                  data-testid="booking-event-max"
                  @click="ask({ type: 'max', event })"
                >
                  {{ t('bookingPages.dates.max') }}
                </UiButton>
                <UiButton
                  variant="ghost"
                  size="sm"
                  :aria-label="`${t('bookingPages.dates.unlink')}: ${event.title}`"
                  data-testid="booking-event-unlink"
                  @click="ask({ type: 'unlink', event })"
                >
                  {{ t('bookingPages.dates.unlink') }}
                </UiButton>
              </div>
            </div>
            <UiAlert v-if="event.problem" variant="warning">
              {{ t(`bookingPages.dates.problems.${event.problem}`) }}
            </UiAlert>
          </li>
        </ul>
      </SettingsCard>
    </template>

    <AddDateDialog
      v-model:open="adding"
      :page="page"
      :linked="events.map((event) => event.eventId)"
    />
    <UiDialog
      v-model:open="open"
      :title="action ? t(`bookingPages.dates.${action.type}Title`) : ''"
      :description="action ? t(`bookingPages.dates.${action.type}Text`) : ''"
      :close-label="t('common.close')"
      size="sm"
      testid="booking-date-action"
    >
      <form
        v-if="action"
        id="booking-date-action-form"
        class="flex flex-col gap-4"
        novalidate
        @submit.prevent="confirm"
      >
        <p v-if="action.type === 'cancel'" class="text-sm font-medium">{{ when(action.date) }}</p>
        <UiField v-if="action.type === 'cancel'" :label="t('bookingPages.dates.message')">
          <UiTextarea
            v-model="text"
            maxlength="1000"
            rows="3"
            data-testid="booking-date-action-text"
          />
        </UiField>
        <UiField
          v-else-if="action.type === 'max'"
          :label="t('bookingPages.registration.maxAttendees')"
          :hint="
            page.maxAttendees
              ? t('bookingPages.dates.maxHint', { count: page.maxAttendees })
              : t('bookingPages.registration.maxAttendeesHint')
          "
          :errors="inputError"
        >
          <UiInput
            v-model="text"
            inputmode="numeric"
            autocomplete="off"
            data-testid="booking-date-action-text"
          />
        </UiField>
        <FormAlert :message="formError" />
      </form>
      <template #footer>
        <UiButton variant="ghost" @click="open = false">{{ t('common.close') }}</UiButton>
        <UiButton
          type="submit"
          form="booking-date-action-form"
          :variant="action?.type === 'cancel' ? 'danger' : 'primary'"
          :loading="pending"
          data-testid="booking-date-action-confirm"
        >
          {{
            action
              ? t(action.type === 'max' ? 'common.save' : `bookingPages.dates.${action.type}`)
              : ''
          }}
        </UiButton>
      </template>
    </UiDialog>
  </div>
</template>
