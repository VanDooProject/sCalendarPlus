<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink, useRoute } from 'vue-router'
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import { ArrowLeft, CalendarX, CircleCheck, Clock, Download, MapPin } from '@lucide/vue'
import type {
  BookingSlotResponse,
  CreatedBookingResponse,
  PublicBookingDateResponse,
} from '@scalenderplus/api-client'
import { UiAlert, UiButton, UiSpinner } from '@scalenderplus/ui'
import { api } from '@/api'
import AuthHeading from '@/components/AuthHeading.vue'
import FormAlert from '@/components/FormAlert.vue'
import AppointmentSummary from '@/components/booking/AppointmentSummary.vue'
import DateList from '@/components/booking/DateList.vue'
import GuestForm from '@/components/booking/GuestForm.vue'
import SlotPicker from '@/components/booking/SlotPicker.vue'
import { bookingKeys } from '@/composables/booking'
import { applyGuestLook } from '@/composables/guestLook'
import { ApiError, call } from '@/lib/apiError'
import { emptyAnswers, type AnswerValues } from '@/lib/bookingAnswers'
import { appointmentIcs } from '@/lib/bookingSlots'
import { localizePage } from '@/lib/bookingTexts'
import { calendarRoute } from '@/lib/embeddedCalendar'
import { postToHost } from '@/lib/embed'
import { errorMessage, isApiError } from '@/lib/errorMessages'
import { browserTimeZone } from '@/lib/timeZones'

/**
 * `/book/{slug}` and, in other websites, `/embed/book/{slug}`: pick a time, fill in the form, done.
 * Pages for registrations offer the dates of events instead; `?date={key}` opens with one of them.
 */
const { t, locale } = useI18n()
const route = useRoute()
const queryClient = useQueryClient()
/** Opened from the calendar of the same frame. */
const toCalendar = calendarRoute(route)
const slug = computed(() => String(route.params.slug ?? ''))

const query = useQuery(
  computed(() => ({
    queryKey: bookingKeys.publicPage(slug.value),
    queryFn: async () => {
      const { data } = await call(
        api.GET('/api/v1/public/booking-pages/{slug}', { params: { path: { slug: slug.value } } }),
      )
      return data
    },
    retry: (count: number, error: unknown) => !(error instanceof ApiError) && count < 2,
    // The form must not change while someone fills it in.
    staleTime: Infinity,
  })),
)
const page = computed(() => query.data.value && localizePage(query.data.value, locale.value))

applyGuestLook(() => query.data.value ?? (query.isPending.value ? undefined : null))

const timeZone = ref(browserTimeZone())
const slot = ref<(BookingSlotResponse & Partial<PublicBookingDateResponse>) | null>(null)
const name = ref('')
const edited = ref<AnswerValues | null>(null)
const answers = computed<AnswerValues>({
  get: () =>
    edited.value ?? emptyAnswers(page.value?.fields ?? [], page.value?.defaultCountry ?? null),
  set: (values) => (edited.value = values),
})
const taken = ref(false)
const result = ref<CreatedBookingResponse | null>(null)

const isEvent = computed(() => page.value?.kind === 'event')
const datesQuery = useQuery(
  computed(() => ({
    queryKey: bookingKeys.publicDates(slug.value),
    queryFn: async () =>
      (
        await call(
          api.GET('/api/v1/public/booking-pages/{slug}/dates', {
            params: { path: { slug: slug.value } },
          }),
        )
      ).data.items,
    enabled: isEvent.value,
    retry: (count: number, error: unknown) => !(error instanceof ApiError) && count < 2,
  })),
)
const dates = computed(() => datesQuery.data.value ?? [])
const linked = computed(() => (typeof route.query.date === 'string' ? route.query.date : null))
const unavailable = ref(false)
/** The date of the link, once: afterwards the guest may look at the others. */
watch(
  () => datesQuery.data.value,
  (found, before) => {
    if (!found || before || !linked.value) return
    const date = found.find((d) => d.key === linked.value)
    if (date?.state === 'open' || date?.state === 'waitlist') slot.value = date
    else unavailable.value = true
  },
  { immediate: true }, // the dates may be known already: a second registration in the same frame
)

const submitLabel = computed(() =>
  !isEvent.value
    ? t('booking.submit')
    : slot.value?.state === 'waitlist'
      ? t('booking.event.joinWaitlist')
      : t(page.value?.requiresApproval ? 'booking.event.request' : 'booking.event.submit'),
)
/** Texts after sending: what the status means for the guest. */
const done = computed(() => {
  if (!result.value) return null
  const { booking, emailSent } = result.value
  const mail = t(emailSent ? 'booking.doneEmail' : 'booking.doneKeepLink')
  if (booking.kind !== 'event') return { title: t('booking.doneTitle'), text: mail }
  return {
    title: t(`booking.event.done.${booking.status}`),
    text: `${booking.status === 'confirmed' ? '' : `${t(`booking.event.next.${booking.status}`)} `}${t(emailSent ? 'booking.event.doneEmail' : 'booking.event.doneKeepLink')}`,
  }
})

const content = ref<HTMLElement>()
async function focusHeading() {
  await nextTick()
  const heading = content.value?.querySelector<HTMLElement>('h1')
  if (!heading) return
  heading.tabIndex = -1
  heading.focus()
}

function pick(value: BookingSlotResponse | PublicBookingDateResponse) {
  slot.value = value
  taken.value = unavailable.value = false
  void focusHeading()
}

function back() {
  slot.value = null
  void focusHeading()
}

async function onTaken() {
  taken.value = true
  back()
  await queryClient.invalidateQueries({
    queryKey: (isEvent.value ? bookingKeys.publicDates : bookingKeys.slots)(slug.value),
  })
}

function onBooked(created: CreatedBookingResponse) {
  result.value = created
  postToHost({ type: 'scal:booked' })
  void focusHeading()
}

function download() {
  if (!result.value) return
  const { booking, url } = result.value
  const link = document.createElement('a')
  link.href = URL.createObjectURL(
    new Blob([appointmentIcs({ ...booking, url })], { type: 'text/calendar' }),
  )
  link.download = `${booking.pageSlug}.ics`
  link.click()
  setTimeout(() => URL.revokeObjectURL(link.href), 10_000)
}
</script>

<template>
  <div ref="content">
    <UiButton v-if="toCalendar" as-child variant="ghost" size="sm" class="mb-4">
      <RouterLink :to="toCalendar" data-testid="booking-to-calendar">
        <ArrowLeft class="size-4" aria-hidden="true" />{{ t('widget.back') }}
      </RouterLink>
    </UiButton>
    <div v-if="query.isPending.value" class="flex flex-col items-center gap-4 py-12">
      <UiSpinner class="size-8 text-primary" :label="t('common.loading')" />
      <h1 class="text-lg font-semibold">{{ t('booking.title') }}</h1>
    </div>

    <div v-else-if="isApiError(query.error.value, 'not_found')" data-testid="booking-not-found">
      <AuthHeading :title="t('booking.notFoundTitle')" :description="t('booking.notFoundText')">
        <template #icon><CalendarX aria-hidden="true" /></template>
      </AuthHeading>
    </div>

    <div v-else-if="!page" class="flex flex-col gap-5">
      <AuthHeading :title="t('booking.loadError')" />
      <FormAlert :message="errorMessage(t, query.error.value)" />
      <UiButton size="lg" @click="query.refetch()">{{ t('common.retry') }}</UiButton>
    </div>

    <div v-else-if="result" class="flex flex-col gap-5" data-testid="booking-done">
      <AuthHeading class="mb-0" :title="done?.title ?? ''" :description="done?.text">
        <template #icon><CircleCheck aria-hidden="true" /></template>
      </AuthHeading>
      <AppointmentSummary v-bind="result.booking" :time-zone="timeZone" />
      <div class="flex flex-col gap-2 sm:flex-row">
        <!-- A new tab: from an embedded page the appointment opens in the app itself. -->
        <UiButton as-child>
          <a :href="result.url" target="_blank" rel="noopener" data-testid="booking-link">
            {{ t(isEvent ? 'booking.event.open' : 'booking.openAppointment') }}
          </a>
        </UiButton>
        <UiButton
          v-if="result.booking.status === 'confirmed'"
          variant="secondary"
          data-testid="booking-ics"
          @click="download"
        >
          <Download class="size-4" aria-hidden="true" />{{ t('booking.addToCalendar') }}
        </UiButton>
      </div>
    </div>

    <div v-else class="flex flex-col gap-6" data-testid="booking-page">
      <header class="flex flex-col gap-3">
        <h1 class="text-2xl font-semibold tracking-tight break-words focus:outline-none">
          {{ page.title }}
        </h1>
        <ul class="flex flex-wrap gap-x-5 gap-y-1.5 text-sm text-on-surface-muted">
          <li v-if="!isEvent" class="flex items-center gap-1.5">
            <Clock class="size-4" aria-hidden="true" />
            {{ t('booking.minutes', { count: page.durationMinutes }) }}
          </li>
          <li v-if="page.location" class="flex items-center gap-1.5">
            <MapPin class="size-4 shrink-0" aria-hidden="true" />{{ page.location }}
          </li>
        </ul>
        <p v-if="page.description && !slot" class="text-sm break-words whitespace-pre-line">
          {{ page.description }}
        </p>
      </header>

      <template v-if="!slot">
        <UiAlert v-if="taken" variant="warning" role="alert" data-testid="booking-taken">
          {{ t(isEvent ? 'booking.event.taken' : 'booking.taken') }}
        </UiAlert>
        <template v-if="isEvent">
          <UiAlert
            v-if="unavailable"
            variant="warning"
            role="alert"
            data-testid="booking-date-unavailable"
          >
            {{ t('booking.event.unavailable') }}
          </UiAlert>
          <UiSpinner
            v-if="datesQuery.isPending.value"
            class="size-6 self-center text-primary"
            :label="t('common.loading')"
          />
          <template v-else-if="datesQuery.isError.value">
            <FormAlert :message="errorMessage(t, datesQuery.error.value)" />
            <UiButton variant="secondary" class="self-start" @click="datesQuery.refetch()">
              {{ t('common.retry') }}
            </UiButton>
          </template>
          <p v-else-if="dates.length === 0" class="text-sm" data-testid="booking-no-dates">
            {{ t('booking.event.none') }}
          </p>
          <DateList v-else :dates="dates" :time-zone="timeZone" @pick="pick" />
        </template>
        <SlotPicker v-else v-model:time-zone="timeZone" :page="page" @pick="pick" />
      </template>
      <template v-else>
        <div class="flex flex-col items-start gap-2">
          <AppointmentSummary
            class="w-full"
            :start="slot.start"
            :end="slot.end"
            :time-zone="timeZone"
          />
          <p v-if="slot.state === 'waitlist'" class="text-sm" data-testid="booking-waitlist-note">
            {{ t('booking.event.waitlistNote') }}
          </p>
          <p v-else-if="isEvent && page.requiresApproval" class="text-sm">
            {{ t('booking.event.approvalNote') }}
          </p>
          <UiButton
            v-if="!isEvent || dates.length > 1"
            variant="ghost"
            size="sm"
            data-testid="booking-change-time"
            @click="back"
          >
            <ArrowLeft class="size-4" aria-hidden="true" />{{
              t(isEvent ? 'booking.event.change' : 'booking.changeTime')
            }}
          </UiButton>
        </div>
        <GuestForm
          v-model:name="name"
          v-model:values="answers"
          :page="page"
          :chosen="slot"
          :submit-label="submitLabel"
          :time-zone="timeZone"
          @booked="onBooked"
          @taken="onTaken"
        />
      </template>
    </div>
  </div>
</template>
