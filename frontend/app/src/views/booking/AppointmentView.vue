<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/vue-query'
import { CalendarCheck, CalendarX, Unlink } from '@lucide/vue'
import { UiAlert, UiButton, UiDialog, UiSpinner } from '@scalenderplus/ui'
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
const cancelled = computed(() => appointment.value?.status === 'cancelled')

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
      ? t(upcoming.value ? 'booking.appointment.disconnected' : 'booking.appointment.started')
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
        t(cancelled ? 'booking.appointment.cancelled' : 'booking.appointment.confirmed')
      "
      role="status"
    >
      <template #icon>
        <CalendarX v-if="cancelled" aria-hidden="true" />
        <CalendarCheck v-else aria-hidden="true" />
      </template>
    </AuthHeading>
    <AppointmentSummary v-bind="appointment" />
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
        {{ t('booking.appointment.cancel') }}
      </UiButton>
      <UiButton v-if="cancelled" as-child variant="secondary">
        <RouterLink :to="{ name: 'book', params: { slug: appointment.pageSlug } }">
          {{ t('booking.appointment.bookAgain') }}
        </RouterLink>
      </UiButton>
    </div>

    <UiDialog
      v-model:open="confirming"
      :title="t('booking.appointment.cancelTitle')"
      :description="t('booking.appointment.cancelText')"
      :close-label="t('common.close')"
      size="sm"
      testid="appointment-cancel-dialog"
    >
      <FormAlert :message="cancelError" />
      <template #footer>
        <UiButton variant="ghost" @click="confirming = false">
          {{ t('booking.appointment.keep') }}
        </UiButton>
        <UiButton
          variant="danger"
          :loading="cancel.isPending.value"
          data-testid="appointment-cancel-confirm"
          @click="cancel.mutate()"
        >
          {{ t('booking.appointment.cancel') }}
        </UiButton>
      </template>
    </UiDialog>
  </div>
</template>
