<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/vue-query'
import { CalendarCheck, CalendarClock, CalendarX, Unlink } from '@lucide/vue'
import { UiAlert, UiButton, UiDialog, UiSpinner } from '@scalendarplus/ui'
import { api } from '@/api'
import AuthHeading from '@/components/AuthHeading.vue'
import FormAlert from '@/components/FormAlert.vue'
import AppointmentSummary from '@/components/booking/AppointmentSummary.vue'
import { bookingKeys } from '@/composables/booking'
import { applyGuestLook } from '@/composables/guestLook'
import { ApiError, call } from '@/lib/apiError'
import { errorMessage, isApiError } from '@/lib/errorMessages'

/** `/appointment?token=…`: the guest's appointment, to look up and cancel. */
const { t } = useI18n()
const route = useRoute()
const queryClient = useQueryClient()
const token = computed(() => (typeof route.query.token === 'string' ? route.query.token : ''))

const query = useQuery(
  computed(() => ({
    queryKey: bookingKeys.appointment(token.value),
    queryFn: async () =>
      (await call(api.POST('/api/v1/public/bookings/lookup', { body: { token: token.value } })))
        .data,
    enabled: token.value !== '',
    retry: (count: number, error: unknown) => !(error instanceof ApiError) && count < 2,
  })),
)
const appointment = computed(() => query.data.value)
applyGuestLook(() =>
  appointment.value
    ? { ...appointment.value, slug: appointment.value.pageSlug }
    : token.value !== '' && query.isPending.value
      ? undefined
      : null,
)
const isEvent = computed(() => appointment.value?.kind === 'event')
const status = computed(() => appointment.value?.status ?? 'confirmed')
const cancelled = computed(() => status.value === 'cancelled')
/** Over: cancelled, or declined by the host. */
const ended = computed(() => cancelled.value || status.value === 'declined')
const waiting = computed(() => ['pending', 'waitlisted'].includes(status.value))
/** Texts below `booking.event` replace those of appointments. */
const text = (key: 'cancel' | 'cancelTitle' | 'cancelText' | 'keep' | 'started' | 'bookAgain') =>
  t(isEvent.value ? `booking.event.appointment.${key}` : `booking.appointment.${key}`)

const upcoming = computed(
  () => !!appointment.value && new Date(appointment.value.start).getTime() > Date.now(),
)

const confirming = ref(false)
const cancel = useMutation({
  mutationFn: async () =>
    (await call(api.POST('/api/v1/public/bookings/cancel', { body: { token: token.value } }))).data,
  onSuccess: (data) => {
    queryClient.setQueryData(bookingKeys.appointment(token.value), data)
    confirming.value = false
  },
})
const cancelError = computed(() =>
  cancel.error.value
    ? isApiError(cancel.error.value, 'conflict')
      ? upcoming.value
        ? t('booking.appointment.disconnected')
        : text('started')
      : errorMessage(t, cancel.error.value)
    : null,
)
</script>

<template>
  <div
    v-if="!token || isApiError(query.error.value, 'token_invalid')"
    data-testid="appointment-invalid"
  >
    <AuthHeading
      :title="t('booking.appointment.invalidTitle')"
      :description="t('booking.appointment.invalidText')"
    >
      <template #icon><Unlink aria-hidden="true" /></template>
    </AuthHeading>
  </div>
  <div v-else-if="query.isPending.value" class="flex flex-col items-center gap-4 py-8">
    <UiSpinner class="size-8 text-primary" :label="t('common.loading')" />
    <h1 class="text-lg font-semibold">{{ t('booking.appointment.title') }}</h1>
  </div>
  <div v-else-if="!appointment" class="flex flex-col gap-5">
    <AuthHeading :title="t('booking.loadError')" />
    <FormAlert :message="errorMessage(t, query.error.value)" />
    <UiButton size="lg" @click="query.refetch()">{{ t('common.retry') }}</UiButton>
  </div>
  <div v-else class="flex flex-col gap-5" data-testid="appointment">
    <AuthHeading
      class="mb-0"
      :title="appointment.title"
      :description="
        isEvent
          ? t(`booking.event.status.${status}`)
          : t(cancelled ? 'booking.appointment.cancelled' : 'booking.appointment.confirmed')
      "
      role="status"
    >
      <template #icon>
        <CalendarX v-if="ended" aria-hidden="true" />
        <CalendarClock v-else-if="waiting" aria-hidden="true" />
        <CalendarCheck v-else aria-hidden="true" />
      </template>
    </AuthHeading>
    <AppointmentSummary v-bind="appointment" />
    <UiAlert
      v-if="appointment.message"
      :title="t('booking.event.message')"
      data-testid="appointment-message"
    >
      <span class="break-words whitespace-pre-line">{{ appointment.message }}</span>
    </UiAlert>
    <UiAlert v-if="appointment.mayHaveChanged" variant="warning" data-testid="appointment-stale">
      {{ t('booking.appointment.mayHaveChanged') }}
      <template v-if="upcoming && !appointment.canCancel">
        {{ t('booking.appointment.disconnected') }}
      </template>
    </UiAlert>
    <div class="flex flex-col gap-2 sm:flex-row">
      <UiButton
        v-if="appointment.canCancel"
        variant="danger"
        data-testid="appointment-cancel"
        @click="confirming = true"
      >
        {{ text('cancel') }}
      </UiButton>
      <UiButton v-if="ended" as-child variant="secondary">
        <RouterLink :to="{ name: 'book', params: { slug: appointment.pageSlug } }">
          {{ text('bookAgain') }}
        </RouterLink>
      </UiButton>
    </div>

    <UiDialog
      v-model:open="confirming"
      :title="text('cancelTitle')"
      :description="text('cancelText')"
      :close-label="t('common.close')"
      size="sm"
      testid="appointment-cancel-dialog"
    >
      <FormAlert :message="cancelError" />
      <template #footer>
        <UiButton variant="ghost" @click="confirming = false">
          {{ text('keep') }}
        </UiButton>
        <UiButton
          variant="danger"
          :loading="cancel.isPending.value"
          data-testid="appointment-cancel-confirm"
          @click="cancel.mutate()"
        >
          {{ text('cancel') }}
        </UiButton>
      </template>
    </UiDialog>
  </div>
</template>
