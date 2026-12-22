<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQueryClient } from '@tanstack/vue-query'
import { CalendarClock } from '@lucide/vue'
import type { BookingAnswerResponse, BookingResponse } from '@scalenderplus/api-client'
import { UiAlert, UiButton, UiDialog, useToast } from '@scalenderplus/ui'
import { api } from '@/api'
import EmptyState from '@/components/EmptyState.vue'
import FormAlert from '@/components/FormAlert.vue'
import { bookingKeys, useBookings } from '@/composables/booking'
import { useCurrentBookingPage } from '@/composables/currentBookingPage'
import { useSession } from '@/composables/session'
import { call } from '@/lib/apiError'
import { countryName } from '@/lib/countries'
import { errorMessage, isApiError } from '@/lib/errorMessages'
import { browserTimeZone } from '@/lib/timeZones'

/** Appointments with the guests' answers, newest booking first. */
const { t, locale } = useI18n()
const toast = useToast()
const queryClient = useQueryClient()
const { user } = useSession()
const { page } = useCurrentBookingPage()
const query = useBookings(computed(() => page.value.id))
const bookings = computed(() => query.data.value?.pages.flatMap((p) => p.items) ?? [])

const timeZone = computed(() => user.value?.timeZone ?? browserTimeZone())
const range = computed(
  () =>
    new Intl.DateTimeFormat(locale.value, {
      dateStyle: 'full',
      timeStyle: 'short',
      timeZone: timeZone.value,
    }),
)
const day = computed(
  () => new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium', timeZone: timeZone.value }),
)
const when = (b: BookingResponse) => range.value.formatRange(new Date(b.start), new Date(b.end))
const canCancel = (b: BookingResponse) =>
  b.status === 'confirmed' && new Date(b.start).getTime() > Date.now()
const title = (b: BookingResponse) => (b.remoteOnly ? t('bookingPages.storage.guest') : b.name)
const status = (b: BookingResponse) =>
  b.status === 'confirmed'
    ? t('bookingPages.appointments.confirmed')
    : t(`bookingPages.appointments.cancelled.${b.cancelledBy ?? 'event'}`)

function shown(answer: BookingAnswerResponse): string {
  if (answer.type === 'checkbox')
    return t(`bookingPages.appointments.${answer.text === 'true' ? 'yes' : 'no'}`)
  if (answer.type === 'date')
    return new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium', timeZone: 'UTC' }).format(
      new Date(`${answer.text}T12:00:00Z`),
    )
  if (answer.address) {
    // The country as a name instead of the code in its own line.
    const code = answer.address.country
    return answer.text
      .split('\n')
      .map((line) => (line === code ? countryName(code, locale.value) : line))
      .join('\n')
  }
  return answer.text
}
const link = (answer: BookingAnswerResponse) =>
  answer.type === 'email'
    ? `mailto:${answer.text}`
    : answer.type === 'phone'
      ? `tel:${answer.text}`
      : answer.type === 'url' && /^https?:\/\//i.test(answer.text)
        ? answer.text
        : null

const cancelling = ref<BookingResponse | null>(null)
const open = computed({
  get: () => cancelling.value !== null,
  set: (value) => {
    if (!value) cancelling.value = null
  },
})
const pending = ref(false)
const cancelError = ref<string | null>(null)
function ask(booking: BookingResponse) {
  cancelError.value = null
  cancelling.value = booking
}
async function cancel() {
  const booking = cancelling.value
  if (!booking) return
  pending.value = true
  try {
    await call(
      api.POST('/api/v1/booking-pages/{id}/bookings/{bookingId}/cancel', {
        params: { path: { id: page.value.id, bookingId: booking.id } },
      }),
    )
    cancelling.value = null
    toast.success(t('bookingPages.appointments.done'))
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: bookingKeys.bookings(page.value.id) }),
      queryClient.invalidateQueries({ queryKey: ['events'] }),
    ])
  } catch (error) {
    cancelError.value = isApiError(error, 'conflict')
      ? t(
          new Date(booking.start).getTime() > Date.now()
            ? 'bookingPages.storage.cannotCancel'
            : 'booking.appointment.started',
        )
      : errorMessage(t, error)
  } finally {
    pending.value = false
  }
}
</script>

<template>
  <div class="flex flex-col gap-4">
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
      v-else-if="bookings.length === 0"
      :title="t('bookingPages.appointments.emptyTitle')"
      :description="t('bookingPages.appointments.emptyText')"
    >
      <template #icon><CalendarClock aria-hidden="true" /></template>
    </EmptyState>
    <UiAlert v-if="bookings.some((b) => b.remoteOnly)" data-testid="booking-remote-note">
      {{ t('bookingPages.storage.list') }}
    </UiAlert>
    <ul v-if="bookings.length > 0" class="flex flex-col gap-3" data-testid="booking-list">
      <li
        v-for="booking in bookings"
        :key="booking.id"
        class="flex flex-col gap-4 rounded-2xl border border-border bg-surface-raised p-5 shadow-xs"
        :data-testid="`booking-${booking.id}`"
      >
        <div class="flex flex-wrap items-start justify-between gap-3">
          <div class="flex min-w-0 flex-col gap-1">
            <h2 class="font-semibold break-words">{{ title(booking) }}</h2>
            <p class="text-sm" :class="{ 'line-through': booking.status === 'cancelled' }">
              {{ when(booking) }}
            </p>
            <p class="text-sm text-on-surface-muted">
              {{ status(booking) }} ·
              {{
                t('bookingPages.appointments.bookedOn', {
                  date: day.format(new Date(booking.createdAt)),
                })
              }}
            </p>
          </div>
          <UiButton
            v-if="canCancel(booking)"
            variant="secondary"
            size="sm"
            :aria-label="t('bookingPages.appointments.cancelOf', { name: title(booking) })"
            data-testid="booking-cancel"
            @click="ask(booking)"
          >
            {{ t('booking.appointment.cancel') }}
          </UiButton>
        </div>
        <dl v-if="booking.answers.length" class="grid gap-x-6 gap-y-3 text-sm sm:grid-cols-2">
          <div v-for="answer in booking.answers" :key="answer.key" class="min-w-0">
            <dt class="text-on-surface-muted">{{ answer.label }}</dt>
            <dd class="break-words whitespace-pre-line">
              <a
                v-if="link(answer)"
                :href="link(answer)!"
                rel="noopener noreferrer nofollow"
                :target="answer.type === 'url' ? '_blank' : undefined"
                class="font-medium text-primary underline-offset-2 hover:underline"
                >{{ shown(answer) }}</a
              >
              <template v-else>{{ shown(answer) }}</template>
            </dd>
          </div>
        </dl>
      </li>
    </ul>
    <UiButton
      v-if="query.hasNextPage.value"
      variant="secondary"
      class="self-center"
      :loading="query.isFetchingNextPage.value"
      @click="query.fetchNextPage()"
    >
      {{ t('bookingPages.appointments.more') }}
    </UiButton>

    <UiDialog
      v-model:open="open"
      :title="t('booking.appointment.cancelTitle')"
      :description="
        t(
          cancelling?.remoteOnly
            ? 'bookingPages.storage.cancelText'
            : 'bookingPages.appointments.cancelText',
        )
      "
      :close-label="t('common.close')"
      size="sm"
      testid="booking-cancel-dialog"
    >
      <FormAlert :message="cancelError" />
      <template #footer>
        <UiButton variant="ghost" @click="open = false">
          {{ t('booking.appointment.keep') }}
        </UiButton>
        <UiButton
          variant="danger"
          :loading="pending"
          data-testid="booking-cancel-confirm"
          @click="cancel"
        >
          {{ t('booking.appointment.cancel') }}
        </UiButton>
      </template>
    </UiDialog>
  </div>
</template>
