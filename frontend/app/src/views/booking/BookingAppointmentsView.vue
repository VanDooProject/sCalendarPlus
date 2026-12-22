<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { useQueryClient } from '@tanstack/vue-query'
import { CalendarClock, Trash2 } from '@lucide/vue'
import type { BookingAnswerResponse, BookingResponse } from '@scalenderplus/api-client'
import {
  UiAlert,
  UiButton,
  UiCheckbox,
  UiDialog,
  UiField,
  UiNativeSelect,
  UiTextarea,
  useToast,
} from '@scalenderplus/ui'
import { api } from '@/api'
import EmptyState from '@/components/EmptyState.vue'
import FormAlert from '@/components/FormAlert.vue'
import { bookingKeys, useBookingDates, useBookings } from '@/composables/booking'
import { useCurrentBookingPage } from '@/composables/currentBookingPage'
import { useSession } from '@/composables/session'
import { dateRange } from '@/lib/bookingDates'
import { fileSize } from '@/lib/bookingFiles'
import { call } from '@/lib/apiError'
import { countryName } from '@/lib/countries'
import { errorMessage, isApiError } from '@/lib/errorMessages'
import { browserTimeZone } from '@/lib/timeZones'

/** Appointments or registrations with the guests' answers, newest booking first. */
const { t, locale } = useI18n()
const toast = useToast()
const queryClient = useQueryClient()
const { user } = useSession()
const { page } = useCurrentBookingPage()
const isEvent = computed(() => page.value.kind === 'event')

/** `?date={key}`: registrations for one date. Kept while another tab is open (this view stays alive). */
const route = useRoute()
const router = useRouter()
const date = ref('')
watch(
  () => route.fullPath,
  () => {
    if (route.name === 'booking-appointments')
      date.value = typeof route.query.date === 'string' ? route.query.date : ''
  },
  { immediate: true },
)
const dates = useBookingDates(
  computed(() => page.value.id),
  () => isEvent.value,
)
const dateOptions = computed(() => [
  { value: '', label: t('bookingPages.registrations.allDates') },
  ...(dates.data.value?.items ?? []).map((d) => ({
    value: d.key,
    label: `${dateRange(d, locale.value, timeZone.value)} · ${d.title}`,
  })),
])
const query = useBookings(
  computed(() => page.value.id),
  () => date.value || undefined,
)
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
  ['confirmed', 'pending', 'waitlisted'].includes(b.status) &&
  new Date(b.start).getTime() > Date.now()
const canDecide = (b: BookingResponse) =>
  ['pending', 'waitlisted', 'declined'].includes(b.status) &&
  new Date(b.start).getTime() > Date.now()
const title = (b: BookingResponse) => (b.remoteOnly ? t('bookingPages.storage.guest') : b.name)
const status = (b: BookingResponse) =>
  b.status === 'cancelled'
    ? t(`bookingPages.appointments.cancelled.${b.cancelledBy ?? 'event'}`)
    : b.status === 'confirmed'
      ? t('bookingPages.appointments.confirmed')
      : t(`bookingPages.registrations.status.${b.status}`)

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

/** Approving or declining a registration, with a message to the guest. */
const deciding = ref<{ booking: BookingResponse; action: 'approve' | 'decline' } | null>(null)
const decideOpen = computed({
  get: () => deciding.value !== null,
  set: (value) => {
    if (!value) deciding.value = null
  },
})
const hostMessage = ref('')
const decidePending = ref(false)
const decideError = ref<string | null>(null)
function askDecision(booking: BookingResponse, action: 'approve' | 'decline') {
  hostMessage.value = ''
  decideError.value = null
  deciding.value = { booking, action }
}
async function decide() {
  if (!deciding.value) return
  const { booking, action } = deciding.value
  decidePending.value = true
  decideError.value = null
  try {
    const init = {
      params: { path: { id: page.value.id, bookingId: booking.id } },
      body: { message: hostMessage.value.trim() || null },
    }
    await call(
      action === 'approve'
        ? api.POST('/api/v1/booking-pages/{id}/bookings/{bookingId}/approve', init)
        : api.POST('/api/v1/booking-pages/{id}/bookings/{bookingId}/decline', init),
    )
    deciding.value = null
    toast.success(t(`bookingPages.registrations.${action}Done`))
  } catch (error) {
    decideError.value = isApiError(error, 'conflict')
      ? t('bookingPages.registrations.conflict')
      : errorMessage(t, error)
  } finally {
    decidePending.value = false
    await refresh()
  }
}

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
    toast.success(
      t(isEvent.value ? 'bookingPages.registrations.cancelled' : 'bookingPages.appointments.done'),
    )
    await Promise.all([refresh(), queryClient.invalidateQueries({ queryKey: ['events'] })])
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

const refresh = () =>
  Promise.all([
    queryClient.invalidateQueries({ queryKey: bookingKeys.bookings(page.value.id) }),
    queryClient.invalidateQueries({ queryKey: bookingKeys.dates(page.value.id) }),
    queryClient.invalidateQueries({ queryKey: ['event-registrations'] }),
  ])

const marking = ref<string | null>(null)
/** Of all appointments with the same email address, so the whole list is loaded again. */
async function setCustomer(booking: BookingResponse, customer: boolean) {
  marking.value = booking.id
  try {
    await call(
      api.PUT('/api/v1/booking-pages/{id}/bookings/{bookingId}/customer', {
        params: { path: { id: page.value.id, bookingId: booking.id } },
        body: { customer },
      }),
    )
    await refresh()
  } catch (error) {
    toast.error(errorMessage(t, error))
  } finally {
    marking.value = null
  }
}

const deleting = ref<BookingResponse | null>(null)
const deleteOpen = computed({
  get: () => deleting.value !== null,
  set: (value) => {
    if (!value) deleting.value = null
  },
})
const allOfGuest = ref(false)
const deletePending = ref(false)
const deleteError = ref<string | null>(null)
function askDelete(booking: BookingResponse) {
  deleteError.value = null
  allOfGuest.value = false
  deleting.value = booking
}
async function removeGuest() {
  const booking = deleting.value
  if (!booking) return
  deletePending.value = true
  try {
    await call(
      api.DELETE('/api/v1/booking-pages/{id}/bookings/{bookingId}', {
        params: {
          path: { id: page.value.id, bookingId: booking.id },
          query: { allOfGuest: allOfGuest.value },
        },
      }),
    )
    deleting.value = null
    toast.success(t('bookingPages.guest.deleted'))
    await Promise.all([refresh(), queryClient.invalidateQueries({ queryKey: ['events'] })])
  } catch (error) {
    deleteError.value = errorMessage(t, error)
  } finally {
    deletePending.value = false
  }
}
</script>

<template>
  <div class="flex flex-col gap-4">
    <UiField v-if="isEvent" :label="t('bookingPages.registrations.date')">
      <UiNativeSelect
        :model-value="date"
        :options="dateOptions"
        data-testid="booking-date-filter"
        @update:model-value="router.replace({ query: $event ? { date: $event } : {} })"
      />
    </UiField>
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
      :title="
        t(
          isEvent
            ? 'bookingPages.registrations.emptyTitle'
            : 'bookingPages.appointments.emptyTitle',
        )
      "
      :description="
        t(isEvent ? 'bookingPages.registrations.emptyText' : 'bookingPages.appointments.emptyText')
      "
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
          <div class="flex flex-wrap gap-2">
            <template v-if="canDecide(booking)">
              <UiButton
                size="sm"
                :aria-label="t('bookingPages.registrations.approveOf', { name: booking.name })"
                data-testid="booking-approve"
                @click="askDecision(booking, 'approve')"
              >
                {{ t('bookingPages.registrations.approve') }}
              </UiButton>
              <UiButton
                v-if="booking.status !== 'declined'"
                variant="secondary"
                size="sm"
                :aria-label="t('bookingPages.registrations.declineOf', { name: booking.name })"
                data-testid="booking-decline"
                @click="askDecision(booking, 'decline')"
              >
                {{ t('bookingPages.registrations.decline') }}
              </UiButton>
            </template>
            <UiButton
              v-if="canCancel(booking) && !canDecide(booking)"
              variant="secondary"
              size="sm"
              :aria-label="
                t(
                  isEvent
                    ? 'bookingPages.registrations.cancelOf'
                    : 'bookingPages.appointments.cancelOf',
                  { name: title(booking) },
                )
              "
              data-testid="booking-cancel"
              @click="ask(booking)"
            >
              {{ t(isEvent ? 'booking.event.appointment.cancel' : 'booking.appointment.cancel') }}
            </UiButton>
          </div>
        </div>
        <p v-if="booking.message" class="text-sm break-words whitespace-pre-line">
          <span class="text-on-surface-muted">{{ t('bookingPages.registrations.message') }}</span>
          {{ booking.message }}
        </p>
        <dl v-if="booking.answers.length" class="grid gap-x-6 gap-y-3 text-sm sm:grid-cols-2">
          <div v-for="answer in booking.answers" :key="answer.key" class="min-w-0">
            <dt class="text-on-surface-muted">{{ answer.label }}</dt>
            <dd class="break-words whitespace-pre-line">
              <ul v-if="answer.files" class="flex flex-col gap-1">
                <li v-for="file in answer.files" :key="file.id">
                  <a
                    v-if="file.available"
                    :href="`/api/v1/booking-pages/${page.id}/bookings/${booking.id}/files/${file.id}`"
                    :download="file.name"
                    class="font-medium text-primary underline-offset-2 hover:underline"
                    data-testid="booking-file"
                    >{{ file.name }}</a
                  >
                  <template v-else>{{ file.name }}</template>
                  <span class="text-on-surface-muted">
                    ·
                    {{
                      file.available
                        ? fileSize(file.size, locale)
                        : t('bookingPages.appointments.fileDeleted')
                    }}</span
                  >
                </li>
              </ul>
              <a
                v-else-if="link(answer)"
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
        <div
          class="flex flex-wrap items-center justify-between gap-x-6 gap-y-3 border-t border-border pt-4"
        >
          <p v-if="booking.remoteOnly" class="text-sm text-on-surface-muted">
            {{
              booking.deleteAfter
                ? t('bookingPages.storage.removedOn', {
                    date: day.format(new Date(booking.deleteAfter)),
                  })
                : ''
            }}
          </p>
          <UiCheckbox
            v-else
            :model-value="booking.customer"
            :disabled="marking === booking.id"
            :label="t('bookingPages.guest.customer')"
            :description="
              booking.deleteAfter
                ? t('bookingPages.guest.deletedOn', {
                    date: day.format(new Date(booking.deleteAfter)),
                  })
                : t('bookingPages.guest.kept')
            "
            data-testid="booking-customer"
            @update:model-value="setCustomer(booking, $event === true)"
          />
          <UiButton
            variant="ghost"
            size="sm"
            :aria-label="t('bookingPages.guest.deleteOf', { name: title(booking) })"
            data-testid="booking-delete"
            @click="askDelete(booking)"
          >
            <Trash2 class="size-4" aria-hidden="true" />{{ t('bookingPages.guest.delete') }}
          </UiButton>
        </div>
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
      v-model:open="decideOpen"
      :title="
        deciding
          ? t(`bookingPages.registrations.${deciding.action}Of`, { name: deciding.booking.name })
          : ''
      "
      :description="t('bookingPages.registrations.decideText')"
      :close-label="t('common.close')"
      size="sm"
      testid="booking-decide-dialog"
    >
      <div class="flex flex-col gap-4">
        <UiField :label="t('bookingPages.dates.message')">
          <UiTextarea
            v-model="hostMessage"
            maxlength="1000"
            rows="3"
            data-testid="booking-decide-message"
          />
        </UiField>
        <FormAlert :message="decideError" />
      </div>
      <template #footer>
        <UiButton variant="ghost" @click="decideOpen = false">{{ t('common.close') }}</UiButton>
        <UiButton
          :variant="deciding?.action === 'decline' ? 'danger' : 'primary'"
          :loading="decidePending"
          data-testid="booking-decide-confirm"
          @click="decide"
        >
          {{ deciding ? t(`bookingPages.registrations.${deciding.action}`) : '' }}
        </UiButton>
      </template>
    </UiDialog>

    <UiDialog
      v-model:open="open"
      :title="
        t(isEvent ? 'booking.event.appointment.cancelTitle' : 'booking.appointment.cancelTitle')
      "
      :description="
        t(
          isEvent
            ? 'bookingPages.registrations.cancelText'
            : cancelling?.remoteOnly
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
          {{ t(isEvent ? 'booking.event.appointment.keep' : 'booking.appointment.keep') }}
        </UiButton>
        <UiButton
          variant="danger"
          :loading="pending"
          data-testid="booking-cancel-confirm"
          @click="cancel"
        >
          {{ t(isEvent ? 'booking.event.appointment.cancel' : 'booking.appointment.cancel') }}
        </UiButton>
      </template>
    </UiDialog>

    <UiDialog
      v-model:open="deleteOpen"
      :title="
        deleting?.remoteOnly
          ? t('bookingPages.storage.deleteTitle')
          : t('bookingPages.guest.confirmTitle', { name: deleting?.name ?? '' })
      "
      :description="
        t(
          deleting?.remoteOnly
            ? 'bookingPages.storage.deleteText'
            : 'bookingPages.guest.confirmText',
        )
      "
      :close-label="t('common.close')"
      size="sm"
      testid="booking-delete-dialog"
    >
      <div class="flex flex-col gap-4">
        <p v-if="deleting && !deleting.remoteOnly && canCancel(deleting)" class="text-sm">
          {{ t('bookingPages.guest.upcoming') }}
        </p>
        <UiCheckbox
          v-if="deleting?.email"
          v-model="allOfGuest"
          :label="t('bookingPages.guest.all', { email: deleting.email })"
          data-testid="booking-delete-all"
        />
        <FormAlert :message="deleteError" />
      </div>
      <template #footer>
        <UiButton variant="ghost" @click="deleteOpen = false">{{ t('common.cancel') }}</UiButton>
        <UiButton
          variant="danger"
          :loading="deletePending"
          data-testid="booking-delete-confirm"
          @click="removeGuest"
        >
          {{ t('bookingPages.guest.delete') }}
        </UiButton>
      </template>
    </UiDialog>
  </div>
</template>
